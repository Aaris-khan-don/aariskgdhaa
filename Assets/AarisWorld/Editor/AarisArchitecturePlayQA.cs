#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Bounded observation of ordinary saved-main startup in a live Editor.
    /// Does not drive the player, spawn actors, accelerate time or save assets.
    /// SessionState and the private receipt survive normal Play Mode reloads.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisArchitecturePlayQA
    {
        const string MainScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string PlanPath = "Assets/Resources/AarisExpansion/WorldExpansionPlan.json";
        const string CatalogPath = "Assets/Resources/AarisExpansion/AarisExpansionCatalog.asset";
        const string Folder = "/tmp/aaris-world-upgrade/play-qa";
        const string RequestPath = "/tmp/aaris-world-upgrade/play-qa-request.json";
        const string Session = "Aaris.ArchitecturePlayQA.";
        const double DeadlineSeconds = 360;
        const double PlacementArtDeadlineSeconds = 240;
        const float ObservationGameSeconds = 5f;
        const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [Serializable] sealed class Request { public string operation; public bool captureGameplayFrame, capturePlacementFrames; }
        [Serializable] sealed class CommandResult { public string operation, status, reason, utc; }
        [Serializable] public sealed class SceneRecord { public string path; public bool loaded, active; }
        [Serializable] public sealed class SourceRecord { public string path, sha256; }
        [Serializable] sealed class Plan
        { public int siteCount; public string targetGameScene; public Site[] sites; }
        [Serializable] sealed class Site
        { public string name, prefabKey; public float x, z, yaw; }
        [Serializable] public sealed class SiteRecord
        {
            public string name, role, expectedPrefab, status, reason;
            public Vector3 plannedPosition, actualPosition;
            public int renderers, colliders;
            public bool actualRoleMatchesCatalog, relocated;
        }
        [Serializable] public sealed class HouseRecord
        {
            public string name, scene;
            public int obstacleReferences, shapes, routes, supportSamples, nativeFloorSamples;
            public bool registered, cachedShapes, cachedRoutes, cachedPointsMatch, floorSupport, colliderEnabled;
            public string failure;
        }
        [Serializable] public sealed class Sample
        {
            public float gameTime, timeScale;
            public double elapsedWallSeconds;
            public string dropPhase;
            public bool landed, playerAlive, spawnComplete, directorEnabled;
            public int spawned, rosterObjects, aliveRivals, activeRivalObjects, physicalControllers,
                visibleBodies, authoredRouteUsers, movedSinceFirstSample, placed, skipped;
        }
        [Serializable] public sealed class Context
        {
            public string graphicsDevice, graphicsApi, quality, pipeline;
            public bool likelySoftwareRenderer;
            public float renderScale, shadowDistance, lodBias;
            public int shadowCascades, msaa, targetFrameRate, maximumLODLevel;
        }
        [Serializable] public sealed class FrameRecord
        {
            public string file, sha256, camera, scope = "One 1280x720 native render from the active gameplay camera's current pose. Screen-space overlay UI is outside Camera.Render; this is not architecture art approval or a performance result.";
            public Vector3 position;
            public Quaternion rotation;
            public float fieldOfView, luminanceDeviation, magentaFraction;
            public int width, height, pngBytes;
            public bool valid;
        }
        [Serializable] public sealed class PlacementSubject
        {
            public string name, role, prefab, scene;
            public int instanceId;
            public Vector3 plannedPosition, position, scale;
            public Quaternion rotation;
            public Bounds worldBounds;
            public bool relocated;
            public float[] lodThresholds;
        }
        [Serializable] public sealed class FallbackRecord
        {
            public string name, detailScene;
            public bool detailSceneLoaded;
            public int silhouetteRenderers, enabledActiveSilhouettes;
        }
        [Serializable] public sealed class CameraContext
        {
            public string scope, rendererType, renderType, antialiasing, antialiasingQuality, volumeTrigger;
            public bool available, additionalDataPresent, allowHDR, allowMSAA, renderShadows, postProcessing;
            public int volumeLayerMask;
            public Vector3 volumeTriggerPosition;
        }
        [Serializable] public sealed class PlacementFrameRecord
        {
            public string id, view, status, reason, clearanceEvidence;
            public string scope = "Supplemental runtime architecture inspection from a temporary untagged camera. Actual placement poses and ordinary LODs; no player, time, renderer, collider or streaming overrides. Camera effects may differ from gameplay; both observed camera contexts are recorded. Neighbor records indicate frustum intersection and residency, not pixel visibility. Image validity is not art approval or Android performance evidence.";
            public FrameRecord image;
            public PlacementSubject[] subjects = Array.Empty<PlacementSubject>();
            public string[] loadedScenes = Array.Empty<string>();
            public FallbackRecord[] neighboringSavedHomes = Array.Empty<FallbackRecord>();
            public Context beforeContext, afterContext;
            public CameraContext gameplayCamera, inspectionCameraBefore, inspectionCameraAfter;
            public Vector3 aim;
            public float gameTime, timeScale, orthographicSize, nearClip, farClip, aspect;
            public bool orthographic, useOcclusionCulling, settingsStable;
            public int gameFrame, cullingMask, errorsBefore, errorsAfter, candidatesTested;
            public double elapsedArtSeconds, renderWallSeconds;
        }
        [Serializable] public sealed class Report
        {
            public string status, reason, reportPath, unity, beganUtc, enteredPlayUtc, finishedUtc;
            public string scope = "Ordinary saved-main Editor startup, runtime placements, real rival objects and cached architecture registration. Assets were read for preflight; this is not a cold-start or Android FPS benchmark.";
            public string playerPolicy = "No player transform/component edits, forced landing, input injection, invulnerability, director overrides, spawn calls or time acceleration.";
            public string rivalScope = "One hundred distinct actual director-roster objects must be observed during ordinary spawning. Peak concurrent/alive counts are separate because rivals can die before spawning finishes. Body counts use the runtime active-visual-root property, not pixel visibility; route users are observed assignments, not complete stair traversals.";
            public string skipReasonScope = "Runtime exposes exact aggregate skip categories and named obstacle warnings. Other missing sites retain an unavailable individual reason; no cause is inferred.";
            public string reservationScope = "Counts read from the actual settled expansion component. Reservation rejections count candidate attempts, not skipped sites; -1 means not yet observed.";
            public string supportScope = "Each route's terminal room/roof point uses the live cached analytic support query. Native collider raycasts cover only currently enabled colliders; streamed-out colliders are not enabled by this check. Traversal QA provides the separate full-path capsule proof.";
            public string placementArtScope = "Optional four fixed runtime-site views start only after all normal startup gates complete within 360 seconds. Their separate 240-second wall budget cannot extend startup. Camera.Render is synchronous: an observed overrun fails, but a native hang requires the external Editor watchdog.";
            public bool requestedFrame, expansionResultObserved, landingObserved, startupGatePassed, placementGatePassed,
                registrationGatePassed, reservationGatePassed, sourceFilesUnchanged, sceneSetupRestored, playModeStopped,
                requestedPlacementFrames, placementFramesGatePassed;
            public int reservedRoadSources = -1, reservedVehicleAprons = -1, reservedRoadsidePoints = -1,
                rejectedReservationCandidates = -1;
            public int plannedSites, plannedHouses, plannedTowers, placed, skippedTerrain, skippedTrees,
                skippedObstacle, skippedResources, actualPlacedObjects, actualPlacedHouses, actualPlacedTowers,
                terrainTiles, peakSpawned, peakRosterObjects, peakAliveRivals, observedDistinctRivalObjects, peakPhysicalControllers,
                peakVisibleBodies, peakRouteUsers, movedRivals, observedErrors, architecturalHomes,
                persistentHomes, runtimeHomes, checkedHomes, nativeFloorSamples, pendingRegistrations;
            public float firstHundredGameTime = -1f, observationGameSeconds;
            public double beganEditorTime, wallDeadlineSeconds = DeadlineSeconds;
            public double normalStartupWallSeconds = -1, placementArtBeganEditorTime,
                placementArtWallSeconds, placementArtDeadlineSeconds = PlacementArtDeadlineSeconds;
            public string placementArtBeganUtc, placementArtFinishedUtc;
            public int originalCursorLock;
            public bool originalCursorVisible;
            public SceneRecord[] originalScenes;
            public SourceRecord[] sources;
            public string[] failures = Array.Empty<string>(), errors = Array.Empty<string>(),
                expansionMessages = Array.Empty<string>(), obstacleSkippedNames = Array.Empty<string>();
            public SiteRecord[] sites = Array.Empty<SiteRecord>();
            public HouseRecord[] houses = Array.Empty<HouseRecord>();
            public Sample[] samples = Array.Empty<Sample>();
            public int[] observedRivalInstanceIds = Array.Empty<int>();
            public Context beforeContext, runtimeContext, afterContext;
            public FrameRecord gameplayFrame;
            public PlacementFrameRecord[] placementFrames = Array.Empty<PlacementFrameRecord>();
        }

        static Report report;
        static double nextPoll, nextSample;
        static AarisThirdPersonPlayer player;
        static AarisOfflineBRDirector director;
        static AarisSettlementExpansion expansion;
        static AarisNearbyColliders grid;
        static AarisArchitecturalCover[] houses;
        static int houseCursor, placementCompleteFrame = -1;
        static bool placementsInspected;
        static readonly Dictionary<int, Vector3> initialRivalPositions = new Dictionary<int, Vector3>(100);
        static readonly HashSet<int> movedRivals = new HashSet<int>();
        delegate bool SupportQuery(Vector3 feet, float maximumRise, float maximumDrop, out float height);
        delegate bool CoverRay(Ray ray, float distance, out float hitDistance);
        delegate bool CoverOverlap(Bounds bounds);
        sealed class CameraCover
        { public AarisArchitecturalCover owner; public CoverRay ray; public CoverOverlap overlap; }
        static CameraCover[] cameraCovers;
        static readonly Collider[] lensHits = new Collider[128];
        static readonly RaycastHit[] sightHits = new RaycastHit[256];
        static readonly string[][] PlacementShotSites = {
            new[] { "ARX_01_OldVillage_detached", "ARX_02_OldVillage_bungalow", "ARX_18_OldVillage_cottage" },
            new[] { "ARX_12_FreightDistrict_cottage" },
            new[] { "ARX_21_CoastalHamlet_detached" },
            new[] { "ARX_14_ForestLookout_watchtower" }
        };
        static readonly string[] PlacementShotIds = { "added_compound", "isolated_cottage", "roadside_house", "forest_tower" };

        static AarisArchitecturePlayQA()
        {
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += ModeChanged;
            Application.logMessageReceived += OnLog;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            EditorApplication.quitting += Quitting;
        }

        [MenuItem("Aaris/CI/Observe normal startup and authored architecture")]
        public static void Run() => Begin(false);
        public static void RunWithGameplayFrame() => Begin(true);
        public static void RunWithPlacementFrames() => Begin(false, true);

        [MenuItem("Aaris/CI/Cancel architecture Play Mode observation")]
        public static void Cancel()
        {
            if (!Active) return;
            Load(); AddFailure("CANCELLED"); Stop("cancelled");
        }

        static bool Active => SessionState.GetString(Session + "state", "").Length != 0;
        static string State => SessionState.GetString(Session + "state", "");

        static void Begin(bool capture, bool placementFrames = false)
        {
            if (Active || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("EDITOR_BUSY");
            Check(!EditorSettings.enterPlayModeOptionsEnabled ||
                (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableSceneReload) == 0,
                "SCENE_RELOAD_REQUIRED_FOR_RESTORABLE_NORMAL_STARTUP");
            foreach (Scene scene in OpenScenes()) Check(!scene.isDirty, "PRESERVE_UNSAVED_SCENE " + scene.path);
            Check(!InProgress("/tmp/aaris-world-upgrade/review-status.json", "capturing", "loading") &&
                !InProgress("/tmp/aaris-world-upgrade/mobile-audit/status.json", "inspecting_native_assets", "compiling_native_gles3_programs"),
                "OTHER_NATIVE_REVIEW_IN_PROGRESS");
            SceneSetup[] setup = EditorSceneManager.GetSceneManagerSetup();
            Check(setup.Length > 0 && setup.All(s => !string.IsNullOrEmpty(s.path)), "SAVED_SCENE_SETUP_REQUIRED");
            string directory = Folder + "/" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
            Directory.CreateDirectory(directory);
            report = new Report { status = "preflight", reportPath = directory + "/report.json",
                unity = Application.unityVersion, beganUtc = DateTime.UtcNow.ToString("O"),
                beganEditorTime = EditorApplication.timeSinceStartup, requestedFrame = capture, requestedPlacementFrames = placementFrames,
                originalCursorLock = (int)Cursor.lockState, originalCursorVisible = Cursor.visible,
                originalScenes = setup.Select(s => new SceneRecord { path = s.path, loaded = s.isLoaded, active = s.isActive }).ToArray(),
                beforeContext = RenderContext() };
            ResetRuntime();
            bool playQueued = false;
            try
            {
                Preflight();
                foreach (Scene scene in OpenScenes()) Check(!scene.isDirty, "PRESERVE_SCENE_CHANGED_DURING_PREFLIGHT " + scene.path);
                SessionState.SetString(Session + "report", report.reportPath);
                SessionState.SetString(Session + "state", "starting");
                SessionState.SetBool(Session + "editReady", false);
                SessionState.SetBool(Session + "preEntryAbort", false);
                SessionState.SetBool(Session + "exitRequestSent", false);
                report.status = "starting"; Save();
                EditorSceneManager.OpenScene(MainScene, OpenSceneMode.Single);
                EditorApplication.isPlaying = true;
                playQueued = true;
            }
            catch (Exception error)
            {
                AddFailure(error.GetType().Name + ": " + error.Message);
                if (Active)
                {
                    if (!playQueued && !EditorApplication.isPlayingOrWillChangePlaymode)
                        SessionState.SetBool(Session + "preEntryAbort", true);
                    Stop("failed");
                }
                else { report.status = "failed"; report.reason = "PREFLIGHT_FAILED"; report.finishedUtc = DateTime.UtcNow.ToString("O"); Save(); }
            }
        }

        static void Preflight()
        {
            Check(File.Exists("/tmp/aaris-world-upgrade/house-apply-receipt.json") &&
                File.Exists("/tmp/aaris-world-upgrade/expansion-receipt.json"), "SAVED_HOUSE_AND_EXPANSION_BAKES_REQUIRED");
            Plan plan = ReadPlan();
            var catalog = AssetDatabase.LoadAssetAtPath<AarisExpansionCatalog>(CatalogPath);
            Check(catalog != null && catalog.architectureSites != null && catalog.architectureSites.Length == 18 && catalog.watchtower != null,
                "BAKED_EIGHTEEN_HOUSE_AND_WATCHTOWER_CATALOG_REQUIRED");
            Check(catalog.architectureSites.All(s => s != null && s.prefab != null) &&
                catalog.architectureSites.Select(s => s.siteName).Distinct(StringComparer.Ordinal).Count() == 18,
                "CATALOG_SITE_IDENTITIES_REQUIRED");
            Check(catalog.cottage == null && catalog.bungalow == null && catalog.detached == null &&
                catalog.openCottage == null && catalog.openBungalow == null && catalog.openDetached == null,
                "UNUSED_LEGACY_HOUSE_CATALOG_REFERENCES_REMAIN");
            var sources = new HashSet<string>(StringComparer.Ordinal) { MainScene, PlanPath, CatalogPath,
                "ProjectSettings/QualitySettings.asset", "ProjectSettings/GraphicsSettings.asset" };
            var sharedMaterialPaths = new HashSet<string>(new[] { "Wall", "Roof", "Trim", "Timber", "Brick" }
                .Select(n => AarisArchitectureMaterials.Root + "/" + n + ".mat"), StringComparer.Ordinal);
            string[] chunks = Directory.GetFiles("Assets/AarisWorld/Scenes/Chunks", "Aaris_*_Detail.unity");
            Check(chunks.Length == 13, "THIRTEEN_SAVED_DETAIL_CHUNKS_REQUIRED");
            foreach (string path in chunks) sources.Add(path);
            foreach (Site site in plan.sites)
            {
                if (site.prefabKey == "watchtower") continue;
                GameObject prefab = catalog.ResolveArchitecture(site.name);
                Check(prefab != null && prefab.GetComponent<AarisArchitecturalCover>() != null &&
                    prefab.GetComponent<AarisArchitecturalTraversal>() != null && prefab.GetComponent<MeshCollider>() != null &&
                    prefab.GetComponent<LODGroup>() != null, "OPEN_HOUSE_PREFAB_ROLE_REQUIRED " + site.name);
                MeshRenderer[] renderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
                Check(renderers.Length == 3 && renderers.All(r => r.sharedMaterials.Length == 3 && r.sharedMaterials.All(m =>
                    m != null && m.enableInstancing && m.shader != null && m.shader.name == "Aaris/Mobile Weathered Architecture" &&
                    sharedMaterialPaths.Contains(AssetDatabase.GetAssetPath(m)))), "SHARED_NEW_HOUSE_SURFACES_REQUIRED " + site.name);
                sources.Add(AssetDatabase.GetAssetPath(prefab));
            }
            sources.Add(AssetDatabase.GetAssetPath(catalog.watchtower));
            if (GraphicsSettings.currentRenderPipeline != null) sources.Add(AssetDatabase.GetAssetPath(GraphicsSettings.currentRenderPipeline));
            foreach (string path in sources.ToArray()) if (File.Exists(path + ".meta")) sources.Add(path + ".meta");
            report.sources = sources.OrderBy(s => s, StringComparer.Ordinal).Select(p => new SourceRecord { path = p, sha256 = Hash(p) }).ToArray();
            report.plannedSites = plan.sites.Length; report.plannedHouses = 18; report.plannedTowers = 5;
        }

        static Plan ReadPlan()
        {
            Plan plan = JsonUtility.FromJson<Plan>(File.ReadAllText(PlanPath));
            Check(plan != null && plan.targetGameScene == MainScene && plan.sites != null && plan.siteCount == 23 && plan.sites.Length == 23 &&
                plan.sites.All(s => s != null && !string.IsNullOrEmpty(s.name)) &&
                plan.sites.Select(s => s.name).Distinct(StringComparer.Ordinal).Count() == 23 &&
                plan.sites.Count(s => s.prefabKey == "watchtower") == 5 &&
                plan.sites.Count(s => s.prefabKey == "cottage" || s.prefabKey == "bungalow" || s.prefabKey == "detached") == 18,
                "CURRENT_TWENTY_THREE_SITE_PLAN_REQUIRED");
            return plan;
        }

        static void Tick()
        {
            if (EditorApplication.timeSinceStartup >= nextPoll)
            { nextPoll = EditorApplication.timeSinceStartup + .5; PollRequest(); }
            if (!Active) return;
            try
            {
                Load();
                if (State == "stopping")
                {
                    RequestExit();
                    bool editReady = SessionState.GetBool(Session + "editReady", false) ||
                        SessionState.GetBool(Session + "preEntryAbort", false);
                    if (editReady && !EditorApplication.isPlayingOrWillChangePlaymode &&
                        !EditorApplication.isCompiling && !EditorApplication.isUpdating) Restore();
                    return;
                }
                if (EditorApplication.isCompiling) { AddFailure("COMPILATION_INTERRUPTED_RUN"); Stop("failed"); return; }
                if (State == "capturing_placements") { CapturePlacementTick(); return; }
                if (EditorApplication.timeSinceStartup - report.beganEditorTime > DeadlineSeconds)
                { AddFailure("NORMAL_STARTUP_WALL_CLOCK_TIMEOUT"); Stop("failed"); return; }
                // Only the EnteredPlayMode event completes the initial domain
                // reload. A stale Edit Mode frame count is not startup proof.
                if (State != "running" || !EditorApplication.isPlaying || Time.frameCount < 2) return;
                if (report.landingObserved && houses != null && houseCursor < houses.Length)
                {
                    // At most two actual houses per Editor update; no all-bot physics loop.
                    InspectHouse(houses[houseCursor++]);
                    if (houseCursor < houses.Length) InspectHouse(houses[houseCursor++]);
                    report.checkedHomes = houseCursor;
                    if (houseCursor == houses.Length) report.registrationGatePassed = report.persistentHomes == 83 &&
                        report.runtimeHomes == report.actualPlacedHouses && report.houses.All(h => h.failure == null);
                }
                if (EditorApplication.timeSinceStartup < nextSample) return;
                nextSample = EditorApplication.timeSinceStartup + 1;
                SampleRuntime(); Save();
            }
            catch (Exception error) { AddFailure(error.GetType().Name + ": " + error.Message); Stop("failed"); }
        }

        static void PollRequest()
        {
            if (!File.Exists(RequestPath)) return;
            var result = new CommandResult { status = "failed", utc = DateTime.UtcNow.ToString("O") };
            try
            {
                Request request = JsonUtility.FromJson<Request>(File.ReadAllText(RequestPath)); File.Delete(RequestPath);
                Check(request != null, "EMPTY_PLAY_QA_REQUEST"); result.operation = request.operation;
                if (request.operation == "run") Begin(request.captureGameplayFrame, request.capturePlacementFrames);
                else if (request.operation == "cancel") Cancel();
                else throw new InvalidOperationException("UNKNOWN_PLAY_QA_OPERATION");
                result.status = request.operation == "run" && !Active ? "failed" : "accepted";
                if (result.status == "failed" && report != null) result.reason = report.reason;
            }
            catch (Exception error) { result.reason = error.GetType().Name + ": " + error.Message; }
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Folder + "/command-result.json", JsonUtility.ToJson(result, true));
        }

        static void ModeChanged(PlayModeStateChange mode)
        {
            if (!Active) return;
            Load();
            if (mode == PlayModeStateChange.EnteredPlayMode) EnteredPlay();
            else if (mode == PlayModeStateChange.ExitingPlayMode && State != "stopping")
            { AddFailure("PLAY_MODE_STOPPED_EXTERNALLY"); Stop("failed"); }
            else if (mode == PlayModeStateChange.EnteredEditMode)
            {
                SessionState.SetBool(Session + "editReady", true);
                if (State != "stopping") { AddFailure("PLAY_ENTRY_OR_OBSERVATION_ENDED_EXTERNALLY"); Stop("failed"); }
            }
        }
        static void EnteredPlay()
        {
            if (State != "starting") return;
            ResetRuntime(); report.enteredPlayUtc = DateTime.UtcNow.ToString("O");
            report.status = "observing_normal_startup"; SessionState.SetString(Session + "state", "running"); Save();
        }
        static void BeforeReload()
        {
            if (State != "running" && State != "capturing_placements") return;
            Load(); AddFailure("UNEXPECTED_RELOAD_DURING_OBSERVATION"); Stop("failed");
        }
        static void Quitting()
        {
            if (!Active) return;
            Load(); AddFailure("EDITOR_QUIT_INTERRUPTED_OBSERVATION");
            report.status = "interrupted"; report.reason = "EDITOR_QUIT_BEFORE_NORMAL_RESTORE_COMPLETED";
            report.finishedUtc = DateTime.UtcNow.ToString("O");
            try { TrySave(); } finally { ClearSession(); }
        }
        static void ResetRuntime()
        {
            player = null; director = null; expansion = null; grid = null; houses = null;
            houseCursor = 0; placementCompleteFrame = -1; placementsInspected = false;
            initialRivalPositions.Clear(); movedRivals.Clear(); nextSample = 0;
            cameraCovers = null;
        }

        static void SampleRuntime()
        {
            if (player == null) player = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
            if (director == null) director = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            if (expansion == null) expansion = Object.FindFirstObjectByType<AarisSettlementExpansion>();
            if (grid == null) grid = Object.FindFirstObjectByType<AarisNearbyColliders>();
            report.terrainTiles = Terrain.activeTerrains.Length;
            report.runtimeContext = RenderContext();
            Check(SceneManager.GetActiveScene().path == MainScene && report.terrainTiles == 4, "NORMAL_SAVED_WORLD_CHANGED");
            if (player == null || director == null || expansion == null || grid == null) return;
            var drop = player.GetComponent<AarisOfflineDrop>();
            var health = player.GetComponent<AarisOfflineHealth>();
            var sample = new Sample { elapsedWallSeconds = EditorApplication.timeSinceStartup - report.beganEditorTime,
                gameTime = Time.time, timeScale = Time.timeScale, dropPhase = drop != null ? drop.Phase.ToString() : "missing",
                landed = drop != null && drop.HasLanded, playerAlive = health != null && !health.IsDead,
                directorEnabled = director.enabled, spawned = Read<int>(director, "spawnedRivals"),
                spawnComplete = Read<bool>(director, "spawnComplete") };
            report.landingObserved |= sample.landed;
            Array roster = Read<Array>(director, "rivals");
            Check(roster != null && roster.Length == 100, "ACTUAL_HUNDRED_SLOT_DIRECTOR_ROSTER_REQUIRED");
            var identities = new HashSet<int>();
            foreach (object value in roster)
            {
                var actor = value as Component; if (actor == null) continue;
                int identity = actor.GetInstanceID(); Check(identities.Add(identity), "DUPLICATE_REAL_RIVAL_OBJECT");
                sample.rosterObjects++;
                if (actor.gameObject.activeInHierarchy) sample.activeRivalObjects++;
                var rivalHealth = actor.GetComponent<AarisOfflineHealth>();
                if (rivalHealth != null && !rivalHealth.IsDead) sample.aliveRivals++;
                var controller = actor.GetComponent<CharacterController>();
                if (controller != null && controller.enabled && controller.gameObject.activeInHierarchy) sample.physicalControllers++;
                if (Flag(actor, "HasVisibleBody")) sample.visibleBodies++;
                if (Read<AarisArchitecturalTraversal>(actor, "architecturalRoute") != null) sample.authoredRouteUsers++;
                if (!initialRivalPositions.TryGetValue(identity, out Vector3 initial)) initialRivalPositions.Add(identity, actor.transform.position);
                else if ((actor.transform.position - initial).sqrMagnitude > .25f) movedRivals.Add(identity);
            }
            sample.movedSinceFirstSample = movedRivals.Count;
            report.peakSpawned = Math.Max(report.peakSpawned, sample.spawned);
            report.peakRosterObjects = Math.Max(report.peakRosterObjects, sample.rosterObjects);
            report.peakAliveRivals = Math.Max(report.peakAliveRivals, sample.aliveRivals);
            report.peakPhysicalControllers = Math.Max(report.peakPhysicalControllers, sample.physicalControllers);
            report.peakVisibleBodies = Math.Max(report.peakVisibleBodies, sample.visibleBodies);
            report.peakRouteUsers = Math.Max(report.peakRouteUsers, sample.authoredRouteUsers);
            report.movedRivals = movedRivals.Count;
            report.observedRivalInstanceIds = initialRivalPositions.Keys.OrderBy(i => i).ToArray();
            report.observedDistinctRivalObjects = report.observedRivalInstanceIds.Length;
            if (sample.spawned == 100 && report.observedDistinctRivalObjects == 100 && report.firstHundredGameTime < 0f)
                report.firstHundredGameTime = Time.time;
            report.observationGameSeconds = report.firstHundredGameTime < 0 ? 0 : Time.time - report.firstHundredGameTime;
            report.placed = expansion.Placed; report.skippedTerrain = expansion.SkippedTerrain;
            report.skippedTrees = expansion.SkippedTrees; report.skippedObstacle = expansion.SkippedObstacle;
            report.skippedResources = expansion.SkippedResources;
            sample.placed = report.placed;
            sample.skipped = report.skippedTerrain + report.skippedTrees + report.skippedObstacle + report.skippedResources;
            Append(ref report.samples, sample, 370);
            if (!placementsInspected && report.expansionResultObserved && sample.placed + sample.skipped == report.plannedSites)
            {
                if (placementCompleteFrame < 0) placementCompleteFrame = Time.frameCount;
                if (Time.frameCount > placementCompleteFrame + 2 && Read<bool>(grid, "indexReady")) InspectPlacements();
            }
            if (sample.landed && health != null && health.IsDead && report.observationGameSeconds < ObservationGameSeconds)
            { AddFailure("NORMAL_MATCH_ENDED_BEFORE_OBSERVATION_COMPLETED"); Stop("failed"); return; }
            if (report.firstHundredGameTime >= 0 && report.observationGameSeconds >= ObservationGameSeconds &&
                placementsInspected && houses != null && houseCursor == houses.Length)
            {
                report.startupGatePassed = sample.landed && sample.spawnComplete && report.peakSpawned == 100 &&
                    report.observedDistinctRivalObjects == 100 && report.movedRivals > 0;
                if (!report.startupGatePassed) AddFailure("NORMAL_STARTUP_OR_RIVAL_ACTIVITY_GATE_FAILED");
                if (!report.placementGatePassed) AddFailure("ACTUAL_PLACEMENT_GATE_FAILED");
                if (!report.registrationGatePassed) AddFailure("ARCHITECTURE_REGISTRATION_GATE_FAILED");
                if (report.requestedFrame) CaptureGameplayFrame();
                report.normalStartupWallSeconds = EditorApplication.timeSinceStartup - report.beganEditorTime;
                if (report.normalStartupWallSeconds > DeadlineSeconds) AddFailure("NORMAL_STARTUP_WALL_CLOCK_TIMEOUT");
                if (report.requestedPlacementFrames && report.failures.Length == 0 && report.observedErrors == 0)
                { BeginPlacementFrames(); return; }
                Stop(report.failures.Length == 0 && report.observedErrors == 0 ? "passed" : "failed");
            }
        }

        static void InspectPlacements()
        {
            report.reservedRoadSources = expansion.ReservedRoadSources;
            report.reservedVehicleAprons = expansion.ReservedVehicleAprons;
            report.reservedRoadsidePoints = expansion.ReservedRoadsidePoints;
            report.rejectedReservationCandidates = expansion.RejectedReservationCandidates;
            report.reservationGatePassed = report.reservedRoadSources == 39 &&
                report.reservedVehicleAprons == 45 && report.reservedRoadsidePoints == 33;
            if (!report.reservationGatePassed)
                AddFailure("RUNTIME_RESERVATION_COUNTS_EXPECTED_39_45_33_ACTUAL_" + report.reservedRoadSources + "_" +
                    report.reservedVehicleAprons + "_" + report.reservedRoadsidePoints);
            Plan plan = ReadPlan(); var catalog = Read<AarisExpansionCatalog>(expansion, "activeCatalog");
            Check(catalog != null, "RUNTIME_CATALOG_MISSING");
            var placed = Read<IList>(expansion, "placed");
            Check(placed != null, "RUNTIME_PLACEMENT_LIST_MISSING");
            var actual = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            foreach (object value in placed)
            {
                var instance = value as GameObject;
                Check(instance != null && instance.activeInHierarchy && instance.transform.parent == expansion.transform,
                    "LIVE_PLACEMENT_OBJECT_MISSING");
                actual.Add(instance.name, instance);
            }
            Check(actual.Keys.All(n => plan.sites.Any(s => s.name == n)), "UNPLANNED_RUNTIME_PLACEMENT");
            report.actualPlacedObjects = actual.Count;
            var rows = new List<SiteRecord>(plan.sites.Length);
            foreach (Site site in plan.sites)
            {
                bool tower = site.prefabKey == "watchtower";
                GameObject expected = tower ? catalog.watchtower : catalog.ResolveArchitecture(site.name);
                Check(expected != null, "RUNTIME_EXPECTED_PREFAB_MISSING " + site.name);
                var row = new SiteRecord { name = site.name, role = tower ? "watchtower" : "baked_open_house",
                    expectedPrefab = AssetDatabase.GetAssetPath(expected), plannedPosition = new Vector3(site.x, 0, site.z) };
                if (actual.TryGetValue(site.name, out GameObject instance))
                {
                    row.status = "placed"; row.reason = "actual_runtime_object"; row.actualPosition = instance.transform.position;
                    row.relocated = new Vector2(row.actualPosition.x - site.x, row.actualPosition.z - site.z).sqrMagnitude > .01f;
                    row.renderers = instance.GetComponentsInChildren<Renderer>(true).Length;
                    row.colliders = instance.GetComponentsInChildren<Collider>(true).Length;
                    row.actualRoleMatchesCatalog = SamePrefabRole(instance, expected, !tower);
                    if (!row.actualRoleMatchesCatalog) AddFailure("PLACED_PREFAB_ROLE_MISMATCH " + site.name);
                    if (tower) report.actualPlacedTowers++; else report.actualPlacedHouses++;
                }
                else
                {
                    row.status = "skipped";
                    row.reason = report.obstacleSkippedNames.Contains(site.name) ? "obstacle_skip_logged_for_this_site" : "individual_reason_not_exposed_by_runtime";
                }
                rows.Add(row);
            }
            report.sites = rows.ToArray();
            report.placementGatePassed = report.reservationGatePassed && report.expansionResultObserved && report.placed == actual.Count && actual.Count == plan.sites.Length &&
                report.actualPlacedHouses == report.plannedHouses && report.actualPlacedTowers == 5 && rows.All(s => s.actualRoleMatchesCatalog) &&
                report.skippedTerrain + report.skippedTrees + report.skippedObstacle + report.skippedResources == 0;
            houses = Object.FindObjectsByType<AarisArchitecturalCover>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(c => c.gameObject.scene.IsValid()).OrderBy(c => c.name, StringComparer.Ordinal).ToArray();
            report.persistentHomes = houses.Count(c => c.name.StartsWith("__AarisPersistentCover_", StringComparison.Ordinal));
            report.runtimeHomes = houses.Count(c => c.transform.IsChildOf(expansion.transform));
            report.architecturalHomes = houses.Length;
            report.pendingRegistrations = Read<IList>(grid, "pendingRuntimeArchitecture").Count;
            Check(report.pendingRegistrations == 0, "UNFLUSHED_RUNTIME_ARCHITECTURE_REGISTRATIONS");
            Check(report.persistentHomes == 83 && report.runtimeHomes == report.actualPlacedHouses &&
                houses.Length == 83 + report.actualPlacedHouses, "ACTUAL_ARCHITECTURE_COMPONENT_COUNTS");
            placementsInspected = true;
        }

        static bool SamePrefabRole(GameObject instance, GameObject prefab, bool house)
        {
            MeshFilter[] actual = instance.GetComponentsInChildren<MeshFilter>(true);
            MeshFilter[] expected = prefab.GetComponentsInChildren<MeshFilter>(true);
            if (actual.Length == 0 || actual.Length != expected.Length) return false;
            for (int i = 0; i < actual.Length; i++)
            {
                var a = actual[i].GetComponent<MeshRenderer>(); var b = expected[i].GetComponent<MeshRenderer>();
                if (actual[i].sharedMesh != expected[i].sharedMesh || a == null || b == null || !a.sharedMaterials.SequenceEqual(b.sharedMaterials)) return false;
            }
            if (!house) return true;
            var collider = instance.GetComponent<MeshCollider>(); var source = prefab.GetComponent<MeshCollider>();
            var cover = instance.GetComponent<AarisArchitecturalCover>(); var traversal = instance.GetComponent<AarisArchitecturalTraversal>();
            var lod = instance.GetComponent<LODGroup>();
            return collider != null && source != null && collider.sharedMesh == source.sharedMesh &&
                cover != null && cover.ShapeCount == prefab.GetComponent<AarisArchitecturalCover>().ShapeCount &&
                traversal != null && traversal.RouteCount == prefab.GetComponent<AarisArchitecturalTraversal>().RouteCount && lod != null && lod.lodCount == 3;
        }

        static void InspectHouse(AarisArchitecturalCover cover)
        {
            var row = new HouseRecord { name = cover != null ? cover.name : "destroyed", scene = cover != null ? cover.gameObject.scene.path : "" };
            try
            {
                Check(cover != null, "RUNTIME_HOUSE_DESTROYED");
                var collider = cover.GetComponent<MeshCollider>(); var traversal = cover.GetComponent<AarisArchitecturalTraversal>();
                Check(collider != null && collider.sharedMesh != null && traversal != null, "HOUSE_RUNTIME_COMPONENTS_MISSING");
                Collider[] obstacles = Read<Collider[]>(grid, "obstacles");
                AarisArchitecturalCover[] indexedCover = Read<AarisArchitecturalCover[]>(grid, "architecturalCover");
                AarisArchitecturalTraversal[] indexedRoutes = Read<AarisArchitecturalTraversal[]>(grid, "architecturalTraversal");
                int index = -1;
                for (int i = 0; i < obstacles.Length; i++) if (obstacles[i] == collider) { row.obstacleReferences++; index = i; }
                row.registered = row.obstacleReferences == 1 && indexedCover != null && indexedRoutes != null &&
                    index < indexedCover.Length && index < indexedRoutes.Length && indexedCover[index] == cover && indexedRoutes[index] == traversal;
                row.shapes = cover.ShapeCount; row.routes = traversal.RouteCount; row.colliderEnabled = collider.enabled;
                row.cachedShapes = Flag(cover, "HasPreparedShapes"); row.cachedRoutes = Flag(traversal, "IsPrepared");
                Check(row.registered && row.cachedShapes && row.cachedRoutes && row.shapes > 0 && row.routes >= 2,
                    "LIVE_GRID_REGISTRATION_OR_CACHES_MISSING");
                var local = Read<AarisArchitecturalTraversal.Route[]>(traversal, "routes");
                var world = Read<Vector3[][]>(traversal, "worldPoints");
                Check(world != null && world.Length == local.Length, "ROUTE_CACHE_DIMENSIONS");
                var query = (SupportQuery)typeof(AarisArchitecturalCover).GetMethod("TrySupportHeightPrepared", Members)
                    .CreateDelegate(typeof(SupportQuery), cover);
                row.cachedPointsMatch = true; row.floorSupport = true;
                for (int route = 0; route < local.Length; route++)
                {
                    Check(world[route] != null && world[route].Length == local[route].points.Length, "ROUTE_POINT_COUNTS");
                    for (int point = 0; point < world[route].Length; point++)
                        row.cachedPointsMatch &= Vector3.Distance(world[route][point], traversal.transform.TransformPoint(local[route].points[point])) < .003f;
                    Vector3 end = world[route][world[route].Length - 1]; row.supportSamples++;
                    row.floorSupport &= query(end + Vector3.up * .08f, .12f, .25f, out float y) && Mathf.Abs(y - end.y) < .04f;
                    if (collider.enabled && collider.gameObject.activeInHierarchy)
                    {
                        row.nativeFloorSamples++; report.nativeFloorSamples++;
                        Check(collider.Raycast(new Ray(end + Vector3.up * .25f, Vector3.down), out RaycastHit hit, .65f) &&
                            hit.normal.y > .68f && Mathf.Abs(hit.point.y - end.y) < .04f, "ENABLED_NATIVE_FLOOR_RAYCAST_FAILED");
                    }
                }
                Check(row.cachedPointsMatch && row.floorSupport, "PLACED_ROUTE_WORLD_POSE_OR_FLOOR_SUPPORT_FAILED");
            }
            catch (Exception error) { row.failure = error.GetType().Name + ": " + error.Message; AddFailure(row.name + ": " + row.failure); }
            Append(ref report.houses, row, 115);
        }

        static void CaptureGameplayFrame()
        {
            Camera camera = player != null ? player.AimCamera : null;
            Check(camera != null && camera.isActiveAndEnabled && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null,
                "ACTIVE_GAMEPLAY_CAMERA_REQUIRED_FOR_REQUESTED_FRAME");
            var frame = new FrameRecord { file = Path.GetDirectoryName(report.reportPath) + "/gameplay.png", camera = camera.name,
                position = camera.transform.position, rotation = camera.transform.rotation, fieldOfView = camera.fieldOfView, width = 1280, height = 720 };
            RenderTexture target = RenderTexture.GetTemporary(frame.width, frame.height, 24, RenderTextureFormat.ARGB32);
            RenderTexture oldTarget = camera.targetTexture, oldActive = RenderTexture.active;
            float aspect = camera.aspect;
            var texture = new Texture2D(frame.width, frame.height, TextureFormat.RGB24, false);
            try
            {
                camera.targetTexture = target; camera.aspect = (float)frame.width / frame.height; camera.Render();
                RenderTexture.active = target; texture.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0); texture.Apply(false);
                byte[] png = texture.EncodeToPNG(); File.WriteAllBytes(frame.file, png); frame.pngBytes = png.Length; frame.sha256 = Hash(frame.file);
                Color32[] pixels = texture.GetPixels32(); double sum = 0, squares = 0; int count = 0, magenta = 0;
                for (int i = 0; i < pixels.Length; i += 131)
                {
                    Color32 p = pixels[i]; double luminance = .2126 * p.r + .7152 * p.g + .0722 * p.b;
                    sum += luminance; squares += luminance * luminance; count++;
                    if (p.r > 180 && p.b > 180 && p.g < 70) magenta++;
                }
                frame.luminanceDeviation = (float)Math.Sqrt(Math.Max(0, squares / count - sum * sum / count / count));
                frame.magentaFraction = (float)magenta / count;
                frame.valid = frame.pngBytes > 12000 && frame.luminanceDeviation >= 2f && frame.magentaFraction < .1f;
                if (!frame.valid) AddFailure("REQUESTED_GAMEPLAY_FRAME_INVALID");
            }
            finally
            {
                camera.targetTexture = oldTarget; camera.aspect = aspect; RenderTexture.active = oldActive;
                Object.DestroyImmediate(texture); RenderTexture.ReleaseTemporary(target); report.gameplayFrame = frame;
            }
        }

        static void BeginPlacementFrames()
        {
            Check(report.startupGatePassed && report.placementGatePassed && report.registrationGatePassed &&
                report.reservationGatePassed && report.normalStartupWallSeconds >= 0 &&
                report.normalStartupWallSeconds <= DeadlineSeconds && report.failures.Length == 0 && report.observedErrors == 0,
                "PLACEMENT_PHOTOS_REQUIRE_COMPLETED_NORMAL_GATES");
            report.placementArtBeganEditorTime = EditorApplication.timeSinceStartup;
            report.placementArtBeganUtc = DateTime.UtcNow.ToString("O");
            report.status = "capturing_runtime_placements";
            SessionState.SetString(Session + "state", "capturing_placements");
            cameraCovers = houses.Select(cover => new CameraCover { owner = cover,
                ray = (CoverRay)typeof(AarisArchitecturalCover).GetMethod("RaycastPrepared", Members).CreateDelegate(typeof(CoverRay), cover),
                overlap = (CoverOverlap)typeof(AarisArchitecturalCover).GetMethod("OverlapsBoundsPrepared", Members).CreateDelegate(typeof(CoverOverlap), cover)
            }).ToArray();
            Save();
        }

        static void CapturePlacementTick()
        {
            report.placementArtWallSeconds = EditorApplication.timeSinceStartup - report.placementArtBeganEditorTime;
            if (report.placementArtWallSeconds > PlacementArtDeadlineSeconds)
            { AddFailure("PLACEMENT_ART_WALL_CLOCK_TIMEOUT"); Stop("failed"); return; }
            Check(EditorApplication.isPlaying && SceneManager.GetActiveScene().path == MainScene &&
                Terrain.activeTerrains.Length == 4 && cameraCovers != null, "PLACEMENT_ART_WORLD_CHANGED");
            if (report.placementFrames.Length < PlacementShotSites.Length)
                CapturePlacementFrame(report.placementFrames.Length); // Exactly one finite view per Editor update.
            if (State != "capturing_placements") return;
            report.placementArtWallSeconds = EditorApplication.timeSinceStartup - report.placementArtBeganEditorTime;
            if (report.placementArtWallSeconds > PlacementArtDeadlineSeconds)
            { AddFailure("PLACEMENT_ART_WALL_CLOCK_TIMEOUT"); Stop("failed"); return; }
            if (report.placementFrames.Length == PlacementShotSites.Length)
            {
                report.placementFramesGatePassed = report.placementFrames.All(f => f.status == "captured" && f.image != null && f.image.valid);
                Stop(report.placementFramesGatePassed && report.failures.Length == 0 && report.observedErrors == 0 ? "passed" : "failed");
            }
            else Save();
        }

        static void CapturePlacementFrame(int index)
        {
            var row = new PlacementFrameRecord { id = PlacementShotIds[index],
                view = index == 0 ? "compound_oblique" : "front_three_quarter", status = "failed",
                gameTime = Time.time, timeScale = Time.timeScale, gameFrame = Time.frameCount,
                errorsBefore = report.observedErrors, beforeContext = RenderContext() };
            GameObject cameraObject = null;
            try
            {
                Check(expansion != null && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "NATIVE_RUNTIME_GRAPHICS_REQUIRED");
                IList live = Read<IList>(expansion, "placed");
                var targets = new List<GameObject>(); var subjects = new List<PlacementSubject>();
                foreach (string name in PlacementShotSites[index])
                {
                    GameObject[] matches = live.Cast<object>().OfType<GameObject>().Where(o => o != null && o.name == name).ToArray();
                    Check(matches.Length == 1 && matches[0].activeInHierarchy && matches[0].transform.parent == expansion.transform,
                        "PHOTO_REQUIRES_ACTUAL_SETTLED_SITE " + name);
                    GameObject instance = matches[0]; SiteRecord observed = report.sites.Single(s => s.name == name);
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(observed.expectedPrefab);
                    Check(observed.status == "placed" && prefab != null && SamePrefabRole(instance, prefab, observed.role != "watchtower"),
                        "PHOTO_SITE_ROLE_CHANGED " + name);
                    var lod = instance.GetComponent<LODGroup>();
                    Check(lod == null || lod.enabled, "PHOTO_LOD_GROUP_DISABLED " + name);
                    subjects.Add(new PlacementSubject { name = name, role = observed.role, prefab = observed.expectedPrefab,
                        scene = instance.scene.path, instanceId = instance.GetInstanceID(), plannedPosition = observed.plannedPosition,
                        position = instance.transform.position, rotation = instance.transform.rotation, scale = instance.transform.lossyScale,
                        relocated = new Vector2(instance.transform.position.x - observed.plannedPosition.x,
                            instance.transform.position.z - observed.plannedPosition.z).sqrMagnitude > .01f,
                        worldBounds = PlacementBounds(instance), lodThresholds = lod != null ?
                            lod.GetLODs().Select(l => l.screenRelativeTransitionHeight).ToArray() : Array.Empty<float>() });
                    targets.Add(instance);
                }
                row.subjects = subjects.ToArray();
                cameraObject = new GameObject("__AarisRuntimePlacementReviewCamera") { hideFlags = HideFlags.HideAndDontSave };
                Camera camera = cameraObject.AddComponent<Camera>(); camera.enabled = false;
                camera.clearFlags = CameraClearFlags.Skybox; camera.allowHDR = true; camera.allowMSAA = true;
                camera.nearClipPlane = .08f; camera.farClipPlane = 500; camera.fieldOfView = 55;
                camera.aspect = 1280f / 720; camera.useOcclusionCulling = true;
                Camera gameplay = player != null ? player.AimCamera : null;
                Check(gameplay != null, "GAMEPLAY_CAMERA_MASK_UNAVAILABLE"); camera.cullingMask = gameplay.cullingMask;
                row.gameplayCamera = ReadCameraContext(gameplay);
                Check(targets.All(t => t.GetComponentsInChildren<Renderer>(true).All(r =>
                    (camera.cullingMask & (1 << r.gameObject.layer)) != 0)), "PLACEMENT_RENDERERS_EXCLUDED_BY_GAMEPLAY_CAMERA_MASK");
                ChoosePlacementView(camera, targets.ToArray(), row, index == 0);
                row.loadedScenes = OpenScenes().Where(s => s.isLoaded).Select(s => s.path).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                row.neighboringSavedHomes = PlacementFallbackContext(camera);
                row.orthographic = camera.orthographic; row.orthographicSize = camera.orthographicSize;
                row.nearClip = camera.nearClipPlane; row.farClip = camera.farClipPlane; row.aspect = camera.aspect;
                row.cullingMask = camera.cullingMask; row.useOcclusionCulling = camera.useOcclusionCulling;
                row.inspectionCameraBefore = ReadCameraContext(camera);
                row.image = new FrameRecord { file = Path.GetDirectoryName(report.reportPath) + "/placement_" + row.id + ".png",
                    camera = camera.name, scope = row.scope, position = camera.transform.position, rotation = camera.transform.rotation,
                    fieldOfView = camera.fieldOfView, width = 1280, height = 720 };
                RenderPlacementFrame(camera, row);
                for (int i = 0; i < targets.Count; i++)
                    Check(targets[i] != null && Vector3.Distance(targets[i].transform.position, row.subjects[i].position) < .001f &&
                        Quaternion.Angle(targets[i].transform.rotation, row.subjects[i].rotation) < .01f &&
                        Vector3.Distance(targets[i].transform.lossyScale, row.subjects[i].scale) < .001f, "PHOTO_SITE_POSE_CHANGED_DURING_RENDER");
                row.status = row.image.valid ? "captured" : "invalid_image";
                if (!row.image.valid) row.reason = "BLANK_MAGENTA_OR_UNINFORMATIVE_NATIVE_IMAGE";
            }
            catch (Exception error) { row.reason = error.GetType().Name + ": " + error.Message; }
            finally
            {
                if (cameraObject != null)
                {
                    try { row.inspectionCameraAfter = ReadCameraContext(cameraObject.GetComponent<Camera>()); }
                    finally { Object.DestroyImmediate(cameraObject); }
                }
                row.afterContext = RenderContext(); row.errorsAfter = report.observedErrors;
                row.settingsStable = JsonUtility.ToJson(row.beforeContext) == JsonUtility.ToJson(row.afterContext);
                if (row.errorsAfter != row.errorsBefore || !row.settingsStable)
                { row.status = "invalid_render_context"; row.reason = "NATIVE_ERRORS_OR_RENDER_SETTINGS_CHANGED_DURING_FRAME"; }
                row.elapsedArtSeconds = EditorApplication.timeSinceStartup - report.placementArtBeganEditorTime;
                Append(ref report.placementFrames, row, 4);
                if (row.status != "captured") AddFailure("PLACEMENT_PHOTO_" + row.id + ": " + row.reason);
            }
        }

        static Bounds PlacementBounds(GameObject root)
        {
            var lod = root.GetComponent<LODGroup>();
            Renderer[] renderers = lod != null && lod.lodCount > 0 ? lod.GetLODs()[0].renderers : root.GetComponentsInChildren<Renderer>(true);
            Check(renderers.Length > 0, "PLACEMENT_VISUAL_BOUNDS_MISSING " + root.name);
            bool first = true; Bounds result = default;
            foreach (Renderer renderer in renderers)
            {
                Check(renderer != null && renderer.enabled && !renderer.forceRenderingOff && renderer.gameObject.activeInHierarchy,
                    "PLACEMENT_RENDERER_NOT_ENABLED " + root.name);
                var filter = renderer.GetComponent<MeshFilter>();
                Check(filter != null && filter.sharedMesh != null, "PLACEMENT_MESH_BOUNDS_MISSING " + root.name);
                foreach (Vector3 corner in Corners(filter.sharedMesh.bounds))
                {
                    Vector3 world = filter.transform.TransformPoint(corner);
                    if (first) { result = new Bounds(world, Vector3.zero); first = false; } else result.Encapsulate(world);
                }
            }
            Check(result.size.sqrMagnitude > 1f && !float.IsNaN(result.extents.sqrMagnitude) && !float.IsInfinity(result.extents.sqrMagnitude),
                "PLACEMENT_VISUAL_BOUNDS_INVALID " + root.name);
            return result;
        }

        static Vector3[] Corners(Bounds bounds)
        {
            var points = new Vector3[8];
            for (int i = 0; i < points.Length; i++) points[i] = bounds.center + Vector3.Scale(bounds.extents,
                new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            return points;
        }

        static void ChoosePlacementView(Camera camera, GameObject[] targets, PlacementFrameRecord row, bool compound)
        {
            Bounds combined = row.subjects[0].worldBounds;
            foreach (PlacementSubject subject in row.subjects.Skip(1)) combined.Encapsulate(subject.worldBounds);
            Quaternion yaw = Quaternion.Euler(0, targets[0].transform.eulerAngles.y, 0);
            row.aim = combined.center; camera.orthographic = compound;
            string rejected = "no finite candidate";
            for (int attempt = 0; attempt < (compound ? 4 : 9); attempt++)
            {
                row.candidatesTested++;
                if (compound)
                {
                    Quaternion rotation = Quaternion.Euler(63, targets[0].transform.eulerAngles.y + attempt * 90, 0);
                    camera.transform.SetPositionAndRotation(combined.center - rotation * Vector3.forward * Mathf.Max(90, combined.extents.magnitude * 2), rotation);
                    float vertical = 0, horizontal = 0;
                    foreach (Vector3 corner in Corners(combined))
                    {
                        Vector3 local = Quaternion.Inverse(rotation) * (corner - combined.center);
                        vertical = Mathf.Max(vertical, Mathf.Abs(local.y)); horizontal = Mathf.Max(horizontal, Mathf.Abs(local.x));
                    }
                    camera.orthographicSize = Mathf.Max(30, vertical, horizontal / camera.aspect) * 1.22f;
                }
                else
                {
                    float distance = Mathf.Max(18, Mathf.Max(combined.size.x, combined.size.z) * 1.6f, combined.size.y * 2.2f) * (1 + attempt / 3 * .25f);
                    float side = attempt % 3 == 0 ? .45f : attempt % 3 == 1 ? -.45f : 0;
                    Vector3 position = combined.center + yaw * new Vector3(side * distance, 0, -distance);
                    if (!PlacementTerrainHeight(position, out float y)) { rejected = "candidate outside actual terrain"; continue; }
                    position.y = y + 1.65f;
                    camera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(row.aim - position, Vector3.up));
                }
                if (PlacementViewClear(camera, targets, row.subjects, out rejected))
                { row.clearanceEvidence = rejected; return; }
            }
            throw new InvalidOperationException("NO_CLEAR_PREDEFINED_RUNTIME_VIEW: " + rejected);
        }

        static bool PlacementViewClear(Camera camera, GameObject[] targets, PlacementSubject[] subjects, out string reason)
        {
            reason = "lens or sightline obstructed"; Vector3 position = camera.transform.position;
            if (!PlacementTerrainHeight(position, out float ground) || position.y < ground + .3f) return false;
            var lens = new Bounds(position, Vector3.one * .36f);
            foreach (CameraCover cover in cameraCovers) if (cover.owner == null || cover.overlap(lens)) return false;
            int lenses = Physics.OverlapSphereNonAlloc(position, .18f, lensHits, ~0, QueryTriggerInteraction.Ignore);
            if (lenses > 0) return false;
            for (int i = 0; i < targets.Length; i++)
            {
                foreach (Vector3 corner in Corners(subjects[i].worldBounds))
                {
                    Vector3 viewport = camera.WorldToViewportPoint(corner);
                    if (viewport.z < camera.nearClipPlane || viewport.z > camera.farClipPlane ||
                        viewport.x < .035f || viewport.x > .965f || viewport.y < .035f || viewport.y > .965f)
                    { reason = "actual target bounds leave framing"; return false; }
                }
                Vector3 delta = subjects[i].worldBounds.center - position; float distance = delta.magnitude - .05f;
                var ray = new Ray(position, delta.normalized);
                foreach (CameraCover cover in cameraCovers)
                    if (!cover.owner.transform.IsChildOf(targets[i].transform) && cover.ray(ray, distance, out _)) return false;
                int hits = Physics.RaycastNonAlloc(ray, sightHits, distance, ~0, QueryTriggerInteraction.Ignore);
                if (hits == sightHits.Length) { reason = "native visibility query saturated"; return false; }
                for (int h = 0; h < hits; h++)
                    if (sightHits[h].collider != null && !sightHits[h].collider.transform.IsChildOf(targets[i].transform)) return false;
            }
            reason = "Lens checked against cached authored solids and active native colliders; each target center has a clear ray and complete bounds inside the frame. This does not prove every pixel is unobstructed.";
            return true;
        }

        static bool PlacementTerrainHeight(Vector3 position, out float height)
        {
            height = float.NegativeInfinity;
            foreach (Terrain terrain in Terrain.activeTerrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                Vector3 origin = terrain.transform.position, size = terrain.terrainData.size;
                if (position.x < origin.x || position.z < origin.z || position.x > origin.x + size.x || position.z > origin.z + size.z) continue;
                height = Mathf.Max(height, terrain.SampleHeight(position) + origin.y);
            }
            return !float.IsInfinity(height) && !float.IsNaN(height);
        }

        static FallbackRecord[] PlacementFallbackContext(Camera camera)
        {
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(camera); var rows = new List<FallbackRecord>();
            foreach (var fallback in Object.FindObjectsByType<AarisChunkFallbackVisibility>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                Renderer[] renderers = Read<Renderer[]>(fallback, "silhouetteRenderers");
                if (renderers == null || !renderers.Any(r => r != null && GeometryUtility.TestPlanesAABB(planes, r.bounds))) continue;
                string path = Read<string>(fallback, "chunkScenePath"); Scene scene = SceneManager.GetSceneByPath(path);
                rows.Add(new FallbackRecord { name = fallback.name, detailScene = path,
                    detailSceneLoaded = scene.IsValid() && scene.isLoaded, silhouetteRenderers = renderers.Length,
                    enabledActiveSilhouettes = renderers.Count(r => r != null && r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy) });
            }
            return rows.OrderBy(r => r.name, StringComparer.Ordinal).ToArray();
        }

        static void RenderPlacementFrame(Camera camera, PlacementFrameRecord row)
        {
            FrameRecord frame = row.image; RenderTexture previous = RenderTexture.active, target = null; Texture2D texture = null;
            double began = EditorApplication.timeSinceStartup;
            try
            {
                target = RenderTexture.GetTemporary(frame.width, frame.height, 24, RenderTextureFormat.ARGB32);
                texture = new Texture2D(frame.width, frame.height, TextureFormat.RGB24, false);
                camera.targetTexture = target; camera.Render(); RenderTexture.active = target;
                texture.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0); texture.Apply(false);
                byte[] png = texture.EncodeToPNG(); File.WriteAllBytes(frame.file, png); frame.pngBytes = png.Length; frame.sha256 = Hash(frame.file);
                Color32[] pixels = texture.GetPixels32(); double sum = 0, squares = 0; int count = 0, magenta = 0;
                for (int i = 0; i < pixels.Length; i += 127)
                {
                    Color32 pixel = pixels[i]; double luminance = .2126 * pixel.r + .7152 * pixel.g + .0722 * pixel.b;
                    sum += luminance; squares += luminance * luminance; count++;
                    if (pixel.r > 180 && pixel.b > 180 && pixel.g < 70) magenta++;
                }
                frame.luminanceDeviation = (float)Math.Sqrt(Math.Max(0, squares / count - sum * sum / count / count));
                frame.magentaFraction = (float)magenta / count;
                frame.valid = frame.pngBytes > 12000 && frame.luminanceDeviation >= 5 && frame.magentaFraction < .001f;
            }
            finally
            {
                camera.targetTexture = null; RenderTexture.active = previous;
                if (texture != null) Object.DestroyImmediate(texture);
                if (target != null) RenderTexture.ReleaseTemporary(target);
                row.renderWallSeconds = EditorApplication.timeSinceStartup - began;
            }
        }

        static CameraContext ReadCameraContext(Camera camera)
        {
            var result = new CameraContext { available = camera != null,
                scope = "Read-only component values. When additionalDataPresent is false, per-camera URP overrides are absent; effective package defaults are not inferred. This does not claim the inspection camera reproduces gameplay post-processing." };
            if (camera == null) return result;
            result.allowHDR = camera.allowHDR; result.allowMSAA = camera.allowMSAA;
            var data = camera.GetComponent<UniversalAdditionalCameraData>();
            result.additionalDataPresent = data != null;
            if (data == null) return result;
            // Public properties verified against the installed URP 17.3 API contract.
            result.renderType = data.renderType.ToString(); result.renderShadows = data.renderShadows;
            result.postProcessing = data.renderPostProcessing; result.antialiasing = data.antialiasing.ToString();
            result.antialiasingQuality = data.antialiasingQuality.ToString(); result.volumeLayerMask = data.volumeLayerMask.value;
            result.volumeTrigger = data.volumeTrigger != null ? data.volumeTrigger.name : "camera_transform";
            result.volumeTriggerPosition = data.volumeTrigger != null ? data.volumeTrigger.position : camera.transform.position;
            ScriptableRenderer renderer = data.scriptableRenderer;
            result.rendererType = renderer != null ? renderer.GetType().FullName : "unavailable";
            return result;
        }

        static void Stop(string outcome)
        {
            if (!Active) return;
            if (!string.IsNullOrEmpty(report.placementArtBeganUtc) && string.IsNullOrEmpty(report.placementArtFinishedUtc))
            {
                report.placementArtWallSeconds = EditorApplication.timeSinceStartup - report.placementArtBeganEditorTime;
                report.placementArtFinishedUtc = DateTime.UtcNow.ToString("O");
                if (report.placementArtWallSeconds > PlacementArtDeadlineSeconds && outcome == "passed")
                { AddFailure("PLACEMENT_ART_WALL_CLOCK_TIMEOUT"); outcome = "failed"; }
            }
            report.status = "stopping"; report.reason = outcome;
            SessionState.SetString(Session + "outcome", outcome); SessionState.SetString(Session + "state", "stopping");
            try { if (!TrySave()) SessionState.SetString(Session + "outcome", "failed"); }
            finally { RequestExit(); }
        }
        static void RequestExit()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode || SessionState.GetBool(Session + "exitRequestSent", false)) return;
            // A receipt write failure must never leave the game running.
            // Mark first so synchronous Editor callbacks cannot request recursively.
            SessionState.SetBool(Session + "exitRequestSent", true);
            try { EditorApplication.isPlaying = false; }
            catch (Exception error)
            {
                SessionState.SetBool(Session + "exitRequestSent", false);
                AddFailure("PLAY_STOP_REQUEST_FAILED: " + error.GetType().Name);
            }
        }
        static void Restore()
        {
            report.playModeStopped = !EditorApplication.isPlayingOrWillChangePlaymode;
            try
            {
                if (OpenScenes().Any(s => s.isDirty)) AddFailure("UNEXPECTED_DIRTY_SCENE_PRESERVED_ON_RESTORE");
                else
                {
                    EditorSceneManager.RestoreSceneManagerSetup(report.originalScenes.Select(s => new SceneSetup
                        { path = s.path, isLoaded = s.loaded, isActive = s.active }).ToArray());
                    SceneSetup[] actual = EditorSceneManager.GetSceneManagerSetup();
                    report.sceneSetupRestored = actual.Length == report.originalScenes.Length &&
                        actual.Select((s, i) => s.path == report.originalScenes[i].path && s.isLoaded == report.originalScenes[i].loaded && s.isActive == report.originalScenes[i].active).All(v => v);
                }
            }
            catch (Exception error) { AddFailure("RESTORE: " + error.GetType().Name + ": " + error.Message); }
            finally
            {
                try { Cursor.lockState = (CursorLockMode)report.originalCursorLock; Cursor.visible = report.originalCursorVisible; }
                catch (Exception error) { AddFailure("CURSOR_RESTORE: " + error.GetType().Name); }
            }
            try
            {
                report.sourceFilesUnchanged = report.sources != null && report.sources.All(s => File.Exists(s.path) && Hash(s.path) == s.sha256);
                if (!report.sourceFilesUnchanged) AddFailure("SAVED_SOURCE_BYTES_CHANGED_DURING_PLAY_QA");
                report.afterContext = RenderContext();
            }
            catch (Exception error) { AddFailure("SOURCE_VERIFICATION: " + error.GetType().Name + ": " + error.Message); }
            if (!report.sceneSetupRestored) AddFailure("ORIGINAL_SCENE_SETUP_NOT_RESTORED");
            string intended = SessionState.GetString(Session + "outcome", "failed");
            report.status = intended == "cancelled" ? "cancelled" : intended == "passed" && report.failures.Length == 0 &&
                report.observedErrors == 0 && report.playModeStopped && report.sceneSetupRestored && report.sourceFilesUnchanged &&
                (!report.requestedPlacementFrames || report.placementFramesGatePassed &&
                    report.placementArtWallSeconds <= PlacementArtDeadlineSeconds) ? "passed" : "failed";
            report.reason = report.status == "passed" ? "NORMAL_STARTUP_PLACEMENTS_AND_LIVE_REGISTRATION_VERIFIED" : "SEE_RUNTIME_COUNTS_ERRORS_AND_LIMITATIONS";
            report.finishedUtc = DateTime.UtcNow.ToString("O");
            bool persisted;
            try { persisted = TrySave(); }
            finally { ClearSession(); }
            if (!persisted)
            {
                report.status = "failed";
                Debug.LogError("AARIS_ARCHITECTURE_PLAY_QA_REPORT_UNAVAILABLE " + report.reportPath);
            }
            Debug.Log("AARIS_ARCHITECTURE_PLAY_QA_" + report.status.ToUpperInvariant() + " " + report.reportPath);
        }
        static void ClearSession()
        {
            SessionState.EraseString(Session + "state"); SessionState.EraseString(Session + "report");
            SessionState.EraseString(Session + "outcome"); SessionState.EraseString(Session + "checkpoint");
            SessionState.SetBool(Session + "editReady", false); SessionState.SetBool(Session + "preEntryAbort", false);
            SessionState.SetBool(Session + "exitRequestSent", false);
        }

        static void OnLog(string message, string stack, LogType kind)
        {
            if (!Active) return;
            Load();
            if (kind == LogType.Error || kind == LogType.Exception || kind == LogType.Assert)
            {
                report.observedErrors++;
                // Preserve every count, but bound synchronous log-callback I/O.
                // Later samples/stop flush the continuing count after the first
                // 64 diagnostic messages; the Console remains untouched.
                if (report.errors.Length < 64) { Append(ref report.errors, message, 64); if (!TrySave()) Stop("failed"); }
            }
            if (message == null || !message.StartsWith("AARIS_EXPANSION_", StringComparison.Ordinal)) return;
            Append(ref report.expansionMessages, message, 48);
            if (message.StartsWith("AARIS_EXPANSION_RESULT ", StringComparison.Ordinal)) report.expansionResultObserved = true;
            const string prefix = "AARIS_EXPANSION_OBSTACLE_SITE ";
            if (message.StartsWith(prefix, StringComparison.Ordinal))
            {
                string name = message.Substring(prefix.Length).Split(' ')[0];
                if (!report.obstacleSkippedNames.Contains(name)) Append(ref report.obstacleSkippedNames, name, 32);
            }
            if (!TrySave()) Stop("failed");
        }
        static void Load()
        {
            if (report != null) return;
            string path = SessionState.GetString(Session + "report", "");
            string checkpoint = SessionState.GetString(Session + "checkpoint", "");
            if (!string.IsNullOrEmpty(checkpoint)) report = JsonUtility.FromJson<Report>(checkpoint);
            else if (!string.IsNullOrEmpty(path) && File.Exists(path)) report = JsonUtility.FromJson<Report>(File.ReadAllText(path));
            if (report == null) throw new InvalidOperationException("PLAY_QA_SESSION_RECEIPT_MISSING");
        }
        static void Save()
        {
            string json = JsonUtility.ToJson(report, true);
            // Keep cleanup state through reload even if disk persistence fails.
            if (Active) SessionState.SetString(Session + "checkpoint", json);
            File.WriteAllText(report.reportPath, json); File.WriteAllText(Folder + "/status.json", json);
        }
        static bool TrySave()
        {
            try { Save(); return true; }
            catch (Exception error)
            {
                AddFailure("RECEIPT_PERSISTENCE_FAILED: " + error.GetType().Name);
                if (Active) SessionState.SetString(Session + "checkpoint", JsonUtility.ToJson(report, true));
                return false;
            }
        }
        static void AddFailure(string reason)
        { if (report != null && !report.failures.Contains(reason)) Append(ref report.failures, reason, 128); }
        static void Append<T>(ref T[] array, T value, int maximum)
        { if (array.Length >= maximum) return; int length = array.Length; Array.Resize(ref array, length + 1); array[length] = value; }
        static T Read<T>(object instance, string name)
        {
            FieldInfo field = instance.GetType().GetField(name, Members);
            Check(field != null, "RUNTIME_FIELD_MISSING " + name); return (T)field.GetValue(instance);
        }
        static bool Flag(object instance, string name)
        {
            PropertyInfo property = instance.GetType().GetProperty(name, Members);
            Check(property != null, "RUNTIME_PROPERTY_MISSING " + name); return (bool)property.GetValue(instance);
        }
        static IEnumerable<Scene> OpenScenes()
        { for (int i = 0; i < SceneManager.sceneCount; i++) yield return SceneManager.GetSceneAt(i); }
        static bool InProgress(string path, params string[] states)
        { if (!File.Exists(path)) return false; string json = File.ReadAllText(path); return states.Any(s => json.Contains("\"status\": \"" + s + "\"")); }
        static void Check(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); }
        static string Hash(string path)
        {
            using (var stream = File.OpenRead(path)) using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        static Context RenderContext()
        {
            string device = SystemInfo.graphicsDeviceName ?? "unknown"; string lower = device.ToLowerInvariant();
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            int quality = QualitySettings.GetQualityLevel();
            return new Context { graphicsDevice = device, graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                likelySoftwareRenderer = lower.Contains("llvmpipe") || lower.Contains("lavapipe") || lower.Contains("swiftshader") || lower.Contains("software"),
                quality = quality >= 0 && quality < QualitySettings.names.Length ? QualitySettings.names[quality] : "unknown",
                pipeline = pipeline != null ? pipeline.name : "other", renderScale = pipeline != null ? pipeline.renderScale : 1,
                shadowDistance = pipeline != null ? pipeline.shadowDistance : QualitySettings.shadowDistance,
                shadowCascades = pipeline != null ? pipeline.shadowCascadeCount : QualitySettings.shadowCascades,
                msaa = pipeline != null ? pipeline.msaaSampleCount : QualitySettings.antiAliasing, targetFrameRate = Application.targetFrameRate,
                lodBias = QualitySettings.lodBias, maximumLODLevel = QualitySettings.maximumLODLevel };
        }
    }
}
#endif
