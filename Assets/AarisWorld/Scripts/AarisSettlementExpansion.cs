using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    [Serializable]
    internal sealed class AarisExpansionPlan
    {
        public int schemaVersion;
        public int mapSizeMetres;
        public string targetGameScene;
        public int siteCount;
        public AarisExpansionSite[] sites;
    }

    [Serializable]
    internal sealed class AarisExpansionSite
    {
        public string name;
        public string district;
        public string prefabKey;
        public bool interactive;
        public float x, z, groundReferenceY, yaw;
        public float width, depth, height;
    }

    /// <summary>
    /// Offline, repeatable map expansion. Existing authored 2 km x 2 km terrain,
    /// buildings, streets, vegetation, 45 car bays, LFS assets, and modified
    /// working files are not altered. New objects exist in the running game.
    /// Skips unsafe sites rather than sculpting or overwriting source TerrainData.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(-80)]
    public sealed class AarisSettlementExpansion : MonoBehaviour
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_TreeClearance =
            new ProfilerMarker("Aaris.Startup.TreeClearance");
#endif
        private const string Scene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const float SeaLevel = -38.07552f;
        private const float MaxGroundDeviation = 1.25f;
        private const float MaxFoundationSlope = 0.55f;
        private const float MaxSlopeDegrees = 10f;
        private const float VegetationMargin = 2.0f;
        private const float ObstacleMargin = 1.25f;
        private const float CorridorMargin = .35f;
        private const int MaximumReservationTriangles = 32768;

        private struct ReservationTriangle
        {
            internal Vector2 a, b, c, min, max;
            internal string source;
        }
        private List<ReservationTriangle> reservationTriangles;
        private Dictionary<AarisExpansionSite, Bounds> placementFootprints;
        private bool reservationsReady;
        private int reservedRoadSources, reservedVehicleAprons, reservedRoadsidePoints;
        private int rejectedReservationCandidates;

        // Deterministic fallback locations shared by Editor and Android.
        // Reuse one array: blocked interactive houses must not allocate new
        // offset arrays in the scene's cold-start placement loop.
        private static readonly Vector2[] RelocationOffsets =
        {
            new Vector2(0f, 18f), new Vector2(18f, 0f),
            new Vector2(0f, -18f), new Vector2(-18f, 0f),
            new Vector2(18f, 18f), new Vector2(-18f, 18f),
            new Vector2(18f, -18f), new Vector2(-18f, -18f),
            new Vector2(0f, 26f), new Vector2(26f, 0f),
            new Vector2(0f, -26f), new Vector2(-26f, 0f)
        };
        // One placement coroutine owns this pair; no concurrent relocation jobs.
        private bool relocationSucceeded;
        private float relocationElevation;

        private readonly Collider[] obstacles = new Collider[96];
        private const int AndroidTreeProbeBudgetPerFrame = 256;
        private const double AndroidTreeProbeBudgetSeconds = 0.001;
        private readonly Dictionary<Terrain, AarisTreeClearanceIndex> treeCache =
            new Dictionary<Terrain, AarisTreeClearanceIndex>();
        // Only clearance records near a planned site (including every possible
        // 26m interactive relocation) can influence settlement placement.
        // The actual native terrain trees and scene visuals remain untouched.
        private const float TreeInterestCellMetres = 32f;
        private const float MaximumTreeClearanceMargin = 3.8f;
        private const float MaximumInteractiveRelocationAxis = 26f;
        private readonly HashSet<long> treeInterestCells = new HashSet<long>(AarisSpatialCellComparer.Instance);
        private readonly List<GameObject> placed = new List<GameObject>(24);
        // The physics engine cannot query distant authored colliders while
        // the nearby streamer has disabled them. Keep its cached bounds.
        private AarisNearbyColliders nearbyColliderBounds;
        private AarisExpansionCatalog activeCatalog;
        private int skippedTerrain, skippedTrees, skippedObstacle, skippedResources;
        private AarisCompoundLootReceipts runtimeLootReceipts;
        private AarisWeaponLootWorld runtimeLootWorld;

        public int Placed => placed.Count;
        public int SkippedTerrain => skippedTerrain;
        public int SkippedTrees => skippedTrees;
        public int SkippedObstacle => skippedObstacle;
        public int SkippedResources => skippedResources;
        public int ReservedRoadSources => reservedRoadSources;
        public int ReservedVehicleAprons => reservedVehicleAprons;
        public int ReservedRoadsidePoints => reservedRoadsidePoints;
        public int RejectedReservationCandidates => rejectedReservationCandidates;
        public int RuntimeLootGeneration => runtimeLootReceipts != null ? runtimeLootReceipts.Generation : 0;
        public int RuntimeLootReceiptCount => runtimeLootReceipts != null ? runtimeLootReceipts.Count : 0;
        public int RuntimeLootRegisteredCount => runtimeLootReceipts != null ? runtimeLootReceipts.AppliedCount : 0;
        public int RuntimeLootPendingCount => runtimeLootReceipts != null ? runtimeLootReceipts.PendingCount : 0;

        private void Awake()
        {
            // Scene-owned, fixed storage: a match reload gets a new generation
            // and cannot reuse a previous match's successful-placement receipts.
            runtimeLootReceipts = new AarisCompoundLootReceipts(gameObject.scene.handle);
        }

        private void OnDestroy()
        {
            if (runtimeLootReceipts != null) runtimeLootReceipts.Close();
            runtimeLootWorld = null;
        }

        public bool TryGetRuntimeLootReceipt(int index, out AarisCompoundLootReceipt receipt)
        {
            receipt = default;
            return runtimeLootReceipts != null && runtimeLootReceipts.TryGet(index, out receipt);
        }

        public bool RegisterPlacedHomeLoot(GameObject instance)
        {
            // Only an already accepted, instantiated settlement can publish.
            // Planned coordinates and skipped/blocked sites never create loot.
            if (instance == null || runtimeLootReceipts == null || !placed.Contains(instance) ||
                instance.scene.handle != gameObject.scene.handle ||
                !instance.TryGetComponent<AarisArchitecturalTraversal>(out var traversal) ||
                !traversal.TryGetGroundEntryLootPoints(out Vector3 primary,
                    out Vector3 ammo, out Vector3 medical)) return false;
            bool added = runtimeLootReceipts.TryRecord(gameObject.scene.handle, instance.name,
                primary, ammo, medical, out int receiptIndex);
            if (receiptIndex < 0) return false;
            if (runtimeLootWorld == null) runtimeLootWorld = FindFirstObjectByType<AarisWeaponLootWorld>();
            FlushRuntimeLoot(runtimeLootWorld);
            return added;
        }

        internal void FlushRuntimeLoot(AarisWeaponLootWorld world)
        {
            if (world == null || runtimeLootReceipts == null ||
                world.gameObject.scene.handle != gameObject.scene.handle) return;
            runtimeLootWorld = world;
            for (int i = 0; i < runtimeLootReceipts.Count; i++)
                if (!runtimeLootReceipts.IsApplied(i) && world.TryRegisterRuntimeCompound(this, i))
                    runtimeLootReceipts.Acknowledge(i);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForScene(SceneManager.GetActiveScene());
        }

        internal static void EnsureForScene(Scene scene)
        {
            if (scene.path != Scene || FindFirstObjectByType<AarisSettlementExpansion>() != null)
                return;
            var root = new GameObject("__AarisAdditionalSettlements");
            if (root.scene != scene) SceneManager.MoveGameObjectToScene(root, scene);
            root.AddComponent<AarisSettlementExpansion>();
        }

        private void Start()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Keep the expansion catalog and its referenced prefab imports
            // away from the initial terrain/player frame on budget Android.
            StartCoroutine(LoadExpansionCatalogAcrossFrames());
#else
            InitializeExpansion(
                Resources.Load<TextAsset>("AarisExpansion/WorldExpansionPlan"),
                Resources.Load<AarisExpansionCatalog>("AarisExpansion/AarisExpansionCatalog"));
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator LoadExpansionCatalogAcrossFrames()
        {
            yield return null;
            ResourceRequest plan = Resources.LoadAsync<TextAsset>(
                "AarisExpansion/WorldExpansionPlan");
            plan.priority = -1;
            yield return plan;
            if (!isActiveAndEnabled) yield break;
            // Never integrate the two different Resources objects in one
            // scripted frame. Existing tree/site budgets still apply later.
            yield return null;
            // The catalog directly references every settlement prefab.
            // Keep its optional native imports behind the same low-memory
            // admission used by cars, rivals and other visual streams.
            // The tiny world-plan JSON remains on its original async path.
            ResourceRequest catalog = null;
            while (isActiveAndEnabled && catalog == null)
            {
                catalog = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<AarisExpansionCatalog>(
                    "AarisExpansion/AarisExpansionCatalog");
                if (catalog == null) yield return null;
            }
            if (!isActiveAndEnabled) yield break;
            yield return catalog;
            if (!isActiveAndEnabled) yield break;
            // Unity can finish native mesh/prefab integration on the ResourceRequest
            // completion frame. Keep JSON deserialization, terrain lookups and
            // settlement setup off that frame and off other streamers' slots.
            // Original world detail, prefab references and site order are unchanged.
            yield return null;
            while (isActiveAndEnabled &&
                   !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                yield return null;
            if (!isActiveAndEnabled) yield break;
            InitializeExpansion(plan.asset as TextAsset,
                catalog.asset as AarisExpansionCatalog);
        }
#endif

        private void InitializeExpansion(TextAsset planAsset, AarisExpansionCatalog catalog)
        {
            if (planAsset == null || catalog == null)
            {
                Debug.LogError("AARIS_EXPANSION_LOCAL_CATALOG_MISSING");
                enabled = false;
                return;
            }

            AarisExpansionPlan plan;
            try { plan = JsonUtility.FromJson<AarisExpansionPlan>(planAsset.text); }
            catch (Exception)
            {
                Debug.LogError("AARIS_EXPANSION_INVALID_PLAN_JSON");
                enabled = false;
                return;
            }
            if (plan == null || plan.schemaVersion != 1 || plan.mapSizeMetres != 2000 ||
                plan.targetGameScene != Scene || plan.sites == null ||
                plan.sites.Length != plan.siteCount || plan.sites.Length > 32)
            {
                Debug.LogError("AARIS_EXPANSION_SCHEMA_OR_WORLD_MISMATCH");
                enabled = false;
                return;
            }

            var terrains = Terrain.activeTerrains;
            if (terrains == null || terrains.Length != 4)
            {
                Debug.LogWarning("AARIS_EXPANSION_FOUR_TERRAIN_TILES_REQUIRED");
                enabled = false;
                return;
            }
            // The streamer's Awake runs at order -250 before this Start.
            // Inspect its already cached bounds without re-enabling physics.
            nearbyColliderBounds = FindFirstObjectByType<AarisNearbyColliders>();
            activeCatalog = catalog;

            var player = FindFirstObjectByType<AarisThirdPersonPlayer>();
            Transform interactionTarget = player != null ? player.transform : null;
            // Sites require multiple terrain/tree/physics probes and some expensive
            // prefab imports. Doing all 21 in one Start() causes a startup spike
            // on budget Android CPUs. Preserve placement/order, but spread the
            // work over frames without touching authored terrain or scene assets.
            StartCoroutine(PlaceSitesAcrossFrames(plan, catalog, terrains, interactionTarget));
        }

        private IEnumerator PlaceSitesAcrossFrames(
            AarisExpansionPlan plan, AarisExpansionCatalog catalog,
            Terrain[] terrains, Transform interactionTarget)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            int examinedThisFrame = 0;
            // The mobile cold-start is already creating the player, URP state,
            // terrain renderer and physics streamer. Avoid adding landmark
            // prefab instantiation to the same opening frame. No houses are
            // removed: Android places one attempted site per subsequent frame.
            bool mobile = Application.platform == RuntimePlatform.Android;
            int attemptsPerFrame = mobile ? 1 : 2;
            try
            {
                // Even if the match exits during the opening-frame delay, the
                // iterator's finally releases its temporary tree cache.
                if (mobile) yield return null;
                yield return BuildReservationsAcrossFrames(plan, catalog, mobile);
                if (!reservationsReady)
                {
                    skippedResources += plan.siteCount;
                    yield break;
                }
                // TerrainData.treeInstances copies an entire native tree array to
                // managed memory at once. On Android, read bounded individual
                // records instead; Unity 6 GetTreeInstance avoids that copy.
                // Preserve the selective retention filter: only trees that can
                // affect a house or any safe relocation enter the temporary index.
                BuildTreeInterestCells(plan);
                foreach (Terrain t in terrains)
                {
                    if (t == null || t.terrainData == null) continue;
                    TerrainData data = t.terrainData;
                    Vector3 origin = t.transform.position;
                    Vector3 size = data.size;
                    var samples = new AarisTreeClearanceIndex();
                    treeCache.Add(t, samples);
                    int treeCount = data.treeInstanceCount;
                    int processed = 0;
                    double sliceDeadline = mobile ? Time.realtimeSinceStartupAsDouble +
                        AndroidTreeProbeBudgetSeconds : 0d;
                    for (int i = 0; i < treeCount; i++)
                    {
                        TreeInstance tree = data.GetTreeInstance(i);
                        float x = origin.x + tree.position.x * size.x;
                        float z = origin.z + tree.position.z * size.z;
                        // Retain only relevant cells, but budget EVERY native
                        // tree probe, including discarded clearance records.
                        if (!float.IsNaN(x) && !float.IsInfinity(x) &&
                            !float.IsNaN(z) && !float.IsInfinity(z) &&
                            treeInterestCells.Contains(
                                TreeInterestKey(TreeInterestCell(x), TreeInterestCell(z))))
                        {
                            float margin = Mathf.Min(3.8f,
                                Mathf.Max(0.5f, tree.widthScale * 1.5f));
                            samples.Add(x, z, margin);
                        }
                        // A fixed item count alone is not a CPU time budget on
                        // throttled phones. Check every 16 records and yield at
                        // either limit; always process some work before yielding.
                        if (mobile && (++processed >= AndroidTreeProbeBudgetPerFrame ||
                            ((processed & 15) == 0 &&
                             Time.realtimeSinceStartupAsDouble >= sliceDeadline)))
                        {
                            processed = 0;
                            yield return null;
                            sliceDeadline = Time.realtimeSinceStartupAsDouble +
                                AndroidTreeProbeBudgetSeconds;
                        }
                    }
                    if (mobile) yield return null;
                }
                foreach (var site in plan.sites)
                {
                    // Budget attempted sites, not just successful instantiations:
                    // unsuccessful tree/physics relocation probes also cost CPU.
                    // Android yields the opening frame; desktop keeps its two-site budget.
                    if (examinedThisFrame >= attemptsPerFrame)
                    {
                        examinedThisFrame = 0;
                        yield return null;
                    }
                    examinedThisFrame++;
                    if (site == null || string.IsNullOrWhiteSpace(site.name) ||
                        !names.Add(site.name) || !CoordinatesValid(site))
                    {
                        skippedResources++;
                        continue;
                    }
                    // Every residential site uses a baked, open architecture asset
                    // when available. Original watchtower assets stay in the catalog.
                    GameObject prefab = ResolveSitePrefab(site, catalog, out GameObject architecture);
                    if (prefab == null || !placementFootprints.ContainsKey(site))
                    {
                        skippedResources++;
                        continue;
                    }
                    if (!TryGround(site, terrains, out Terrain support, out float y) ||
                        !ArchitectureGroundMatches(site, terrains, y))
                    {
                        skippedTerrain++;
                        continue;
                    }
                    // Vegetation can obstruct a planned interactive entrance just as
                    // a building can. Both cases must use the SAME bounded, fully
                    // revalidated relocation search before an interactive home is
                    // skipped. Closed houses remain pinned to their authored sites.
                    bool blockedByReservation = ReservedCorridorBlocks(site, out string reservedSource);
                    bool blockedByTrees = !blockedByReservation && TreesBlock(site, terrains);
                    bool blockedByCollider = !blockedByReservation && !blockedByTrees && CollidersBlock(site, y);
                    if (blockedByReservation || blockedByTrees || blockedByCollider)
                    {
                        bool relocated = false;
                        if (site.interactive)
                        {
#if UNITY_ANDROID && !UNITY_EDITOR
                            // A blocked entrance can require up to twelve terrain,
                            // tree and physics probes. Never execute that entire
                            // relocation search in one budget Android frame.
                            // The site is not skipped while the search is pending.
                            yield return RelocateInteractiveSiteAcrossFrames(site, terrains);
                            relocated = relocationSucceeded;
                            if (relocated) y = relocationElevation;
#else
                            relocated = TryRelocateInteractiveSite(site, terrains, out y);
#endif
                        }
                        if (!relocated)
                        {
                            if (blockedByTrees) skippedTrees++;
                            else
                            {
                                skippedObstacle++;
                                Debug.LogWarning((blockedByReservation ? "AARIS_EXPANSION_RESERVED_SITE " : "AARIS_EXPANSION_OBSTACLE_SITE ") + site.name +
                                    (blockedByReservation ? " source=" + reservedSource : "") +
                                    " x=" + site.x.ToString("F1") + " z=" + site.z.ToString("F1"));
                            }
                            continue;
                        }
                    }

#if UNITY_ANDROID && !UNITY_EDITOR
                    // Terrain, tree and overlap probes ran during site validation.
                    // Put the ensuing native prefab creation on another rendered
                    // frame, without gating essential world/tree clearance work.
                    // Keep every authored landmark and its original visual LODs.
                    yield return null;
                    // Site validation never consumes an optional build slot.
                    // Only a fully valid house/watchtower admission competes
                    // with cars, ground loot, motorcycles and medical visuals.
                    // This yields rather than skipping any authored landmark.
                    while (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                        yield return null;
#endif
                    Vector3 position = new Vector3(site.x, y - 0.025f, site.z);
                    Quaternion rotation = Quaternion.Euler(0f, site.yaw, 0f);
                    // Openings are physical holes in the baked collision mesh.
                    // A legacy fallback also omits all door leaves and glass panels.
                    GameObject instance = site.interactive && architecture == null
                        ? AarisModularHouse.Create(position, rotation, site.width,
                            site.depth, site.height, transform, interactionTarget, prefab,
                            includePanels: false)
                        : Instantiate(prefab, position, rotation, transform);
                    if (instance == null)
                    {
                        skippedResources++;
                        continue;
                    }
                    instance.name = site.name;
                    // Register the complete authored house immediately. A later
                    // optional cosmetic pass must never lose it on cancellation.
                    placed.Add(instance);
                    RegisterPlacedHomeLoot(instance);
                    // Reuse ONE shared URP Lit material and ONE combined mesh per
                    // house for roof fascia, foundation plinth and corner trim.
                    // No extra colliders, so door and window apertures stay open.
                    if (architecture == null && (site.prefabKey == "cottage" ||
                        site.prefabKey == "bungalow" ||
                        site.prefabKey == "detached"))
                    {
#if UNITY_ANDROID && !UNITY_EDITOR
                        // Instantiating a house and uploading its additional
                        // combined facade mesh in ONE frame stacks native CPU/GPU
                        // integration costs. Preserve every mesh and texture but
                        // defer the optional trim until a DIFFERENT admitted frame.
                        yield return null;
                        while (isActiveAndEnabled && instance != null &&
                            !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                            yield return null;
                        if (!isActiveAndEnabled || instance == null) yield break;
#endif
                        AarisHouseFacadeTrim.Install(instance,
                            site.width, site.depth, site.height);
                    }
                }
            }
            finally
            {
                // Release compact clearance caches when placement finishes or
                // the coroutine is cancelled; do not retain them all match
                // or the coroutine is cancelled during a scene transition.
                treeCache.Clear();
                treeInterestCells.Clear();
                reservationTriangles = null;
                placementFootprints = null;
                reservationsReady = false;
            }
            Debug.Log("AARIS_EXPANSION_RESULT placed=" + placed.Count +
                " planned=" + plan.siteCount + " terrain_skips=" + skippedTerrain +
                " tree_skips=" + skippedTrees + " obstacle_skips=" + skippedObstacle +
                " asset_skips=" + skippedResources + " reserved_candidate_rejections=" + rejectedReservationCandidates);
        }

        private static GameObject ResolveSitePrefab(AarisExpansionSite site,
            AarisExpansionCatalog catalog, out GameObject architecture)
        {
            bool residential = site.prefabKey == "cottage" ||
                site.prefabKey == "bungalow" || site.prefabKey == "detached";
            architecture = residential ? catalog.ResolveArchitecture(site.name) : null;
            return architecture != null ? architecture : !site.interactive && residential
                ? catalog.ResolveOpen(site.prefabKey) : catalog.Resolve(site.prefabKey);
        }

        // Asphalt and the saved vehicle exit aprons are deliberately visual-only
        // meshes. Physics overlap queries cannot protect their driving corridors.
        // Read the 39 native ribbons once, keep only nearby projected triangles,
        // and release this startup-only cache when the 21 placements finish.
        private IEnumerator BuildReservationsAcrossFrames(AarisExpansionPlan plan,
            AarisExpansionCatalog catalog, bool mobile)
        {
            reservationsReady = false;
            reservedRoadSources = reservedVehicleAprons = reservedRoadsidePoints = 0;
            rejectedReservationCandidates = 0;
            reservationTriangles = new List<ReservationTriangle>(1024);
            placementFootprints = new Dictionary<AarisExpansionSite, Bounds>(plan.siteCount);
            var interests = new List<Rect>(plan.siteCount);
            var filters = new List<MeshFilter>(128);
            foreach (AarisExpansionSite site in plan.sites)
            {
                if (site == null || !CoordinatesValid(site)) continue;
                GameObject prefab = ResolveSitePrefab(site, catalog, out _);
                if (!TryPrefabBounds(prefab, site, filters, out Bounds footprint))
                {
                    ReservationFailure("prefab_bounds:" + site.name);
                    yield break;
                }
                placementFootprints[site] = footprint;
                ProjectFootprint(site, footprint, CorridorMargin,
                    out Vector2 center, out Vector2 half, out float cosine, out float sine);
                float relocation = site.interactive ? MaximumInteractiveRelocationAxis : 0f;
                Vector2 extent = new Vector2(Mathf.Abs(cosine) * half.x + Mathf.Abs(sine) * half.y,
                    Mathf.Abs(sine) * half.x + Mathf.Abs(cosine) * half.y) + Vector2.one * relocation;
                interests.Add(Rect.MinMaxRect(center.x - extent.x, center.y - extent.y,
                    center.x + extent.x, center.y + extent.y));
                if (mobile) yield return null;
            }
            if (interests.Count == 0)
            {
                ReservationFailure("no_valid_site_footprints");
                yield break;
            }

            GameObject roads = GameObject.Find("RoadNetwork");
            GameObject aprons = GameObject.Find("FoundationsAndAprons");
            GameObject bays = GameObject.Find("VehicleSpawns");
            if (roads == null || aprons == null || bays == null)
            {
                ReservationFailure("authored_road_or_vehicle_roots_missing");
                yield break;
            }
            filters.Clear();
            roads.GetComponentsInChildren(true, filters);
            var vertices = new List<Vector3>(4096);
            var indices = new List<int>(8192);
            foreach (MeshFilter filter in filters)
            {
                if (filter.name.EndsWith("_Markings", StringComparison.Ordinal)) continue;
                // Static batching replaces sharedMesh with a combined render buffer.
                // The catalog retains each road's readable local-space placement data.
                Mesh mesh = catalog.ResolveRoadReservationMesh(filter.name);
                if (mesh == null) mesh = filter.sharedMesh;
                if (mesh == null || !mesh.isReadable || mesh.vertexCount < 3 ||
                    mesh.vertexCount > 65536 || mesh.subMeshCount != 1 ||
                    mesh.GetTopology(0) != MeshTopology.Triangles || mesh.GetIndexCount(0) < 3 ||
                    mesh.GetIndexCount(0) > 196608 || mesh.GetIndexCount(0) % 3 != 0)
                {
                    ReservationFailure("road_mesh:" + filter.name);
                    yield break;
                }
                reservedRoadSources++;
                Matrix4x4 toWorld = filter.transform.localToWorldMatrix;
                Bounds world = TransformBounds(toWorld, mesh.bounds);
                if (!Finite(world.center) || !Finite(world.size) || world.size.x <= 0f || world.size.z <= 0f)
                {
                    ReservationFailure("road_bounds:" + filter.name);
                    yield break;
                }
                if (InterestsOverlap(interests, new Vector2(world.min.x, world.min.z),
                    new Vector2(world.max.x, world.max.z)))
                {
                    if (!TryReadRoad(mesh, vertices, indices))
                    {
                        ReservationFailure("road_read:" + filter.name);
                        yield break;
                    }
                    int processed = 0;
                    double deadline = Time.realtimeSinceStartupAsDouble + AndroidTreeProbeBudgetSeconds;
                    for (int i = 0; i < indices.Count; i += 3)
                    {
                        int ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
                        if ((uint)ia >= vertices.Count || (uint)ib >= vertices.Count || (uint)ic >= vertices.Count)
                        {
                            ReservationFailure("road_index:" + filter.name);
                            yield break;
                        }
                        Vector3 a = toWorld.MultiplyPoint3x4(vertices[ia]);
                        Vector3 b = toWorld.MultiplyPoint3x4(vertices[ib]);
                        Vector3 c = toWorld.MultiplyPoint3x4(vertices[ic]);
                        if (!Finite(a) || !Finite(b) || !Finite(c) ||
                            !AddReservation(new Vector2(a.x, a.z), new Vector2(b.x, b.z),
                                new Vector2(c.x, c.z), filter.name, interests))
                        {
                            ReservationFailure("road_triangle_or_budget:" + filter.name);
                            yield break;
                        }
                        if (mobile && (++processed >= AndroidTreeProbeBudgetPerFrame ||
                            ((processed & 15) == 0 && Time.realtimeSinceStartupAsDouble >= deadline)))
                        {
                            processed = 0;
                            yield return null;
                            deadline = Time.realtimeSinceStartupAsDouble + AndroidTreeProbeBudgetSeconds;
                        }
                    }
                }
                if (mobile) yield return null;
            }

            filters.Clear();
            aprons.GetComponentsInChildren(true, filters);
            foreach (MeshFilter filter in filters)
            {
                const string suffix = "_Apron";
                if (!filter.name.StartsWith("VehicleSpawnPoint_", StringComparison.Ordinal) ||
                    !filter.name.EndsWith(suffix, StringComparison.Ordinal)) continue;
                filter.TryGetComponent(out MeshRenderer renderer);
                string markerName = filter.name.Substring(0, filter.name.Length - suffix.Length);
                Transform marker = bays.transform.Find(markerName);
                // Renderer.bounds stays in world space for this individual apron.
                Bounds world = renderer != null ? renderer.bounds : default;
                if (renderer == null || marker == null || !Finite(world.center) || !Finite(world.size) ||
                    world.size.x < 2f || world.size.z < 2f ||
                    marker.position.x < world.min.x || marker.position.x > world.max.x ||
                    marker.position.z < world.min.z || marker.position.z > world.max.z ||
                    !AddReservationRectangle(new Vector2(world.center.x, world.center.z),
                        new Vector2(world.extents.x, world.extents.z), 0f, filter.name, interests))
                {
                    ReservationFailure("vehicle_apron:" + filter.name);
                    yield break;
                }
                reservedVehicleAprons++;
                if (mobile) yield return null;
            }

            TextAsset pointAsset;
#if UNITY_ANDROID && !UNITY_EDITOR
            yield return AarisVehiclePointManifest.LoadAndroidAsync();
            pointAsset = AarisVehiclePointManifest.AndroidCached;
#else
            pointAsset = Resources.Load<TextAsset>("AarisVehicles/vehicle_candidates");
#endif
            AarisVehiclePointsFile points = ReadVehicleReservations(pointAsset);
            if (points == null)
            {
                ReservationFailure("vehicle_manifest");
                yield break;
            }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int hubPoints = 0;
            foreach (AarisVehiclePoint point in points.candidates)
            {
                if (point == null || string.IsNullOrEmpty(point.id) || !ids.Add(point.id) ||
                    !Finite(new Vector3(point.x, point.y, point.z)) || !Finite(point.yaw) ||
                    (point.kind != "hub" && point.kind != "roadside"))
                {
                    ReservationFailure("vehicle_manifest_point");
                    yield break;
                }
                if (point.kind == "hub") { hubPoints++; continue; }
                // Existing VehicleWorld caps its clearance at 2.15*.55 by
                // 5.50*.55 metres. Round those HALF extents out, not in.
                if (!AddReservationRectangle(new Vector2(point.x, point.z),
                    new Vector2(1.2f, 3.05f), point.yaw, point.id, interests))
                {
                    ReservationFailure("vehicle_reservation_budget");
                    yield break;
                }
                reservedRoadsidePoints++;
                if (mobile) yield return null;
            }
            if (reservedRoadSources != 39 || reservedVehicleAprons != 45 ||
                hubPoints != 45 || reservedRoadsidePoints != 33)
            {
                ReservationFailure("authored_source_counts");
                yield break;
            }
            reservationsReady = true;
            Debug.Log("AARIS_EXPANSION_RESERVATIONS_READY roads=" + reservedRoadSources +
                " vehicle_aprons=" + reservedVehicleAprons + " roadside=" + reservedRoadsidePoints +
                " retained_triangles=" + reservationTriangles.Count);
        }

        private static void ReservationFailure(string reason) =>
            Debug.LogError("AARIS_EXPANSION_RESERVATIONS_INVALID reason=" + reason);

        private static bool TryReadRoad(Mesh mesh, List<Vector3> vertices, List<int> indices)
        {
            try
            {
                vertices.Clear(); indices.Clear();
                mesh.GetVertices(vertices);
                mesh.GetTriangles(indices, 0);
                return vertices.Count >= 3 && indices.Count >= 3 && indices.Count % 3 == 0;
            }
            catch (Exception) { return false; }
        }

        private static AarisVehiclePointsFile ReadVehicleReservations(TextAsset asset)
        {
            if (asset == null) return null;
            try
            {
                var file = JsonUtility.FromJson<AarisVehiclePointsFile>(asset.text);
                return file != null && file.schema == 1 && file.sizeMetres == 2000 &&
                    file.hubCount == 45 && file.roadsideCount == 33 &&
                    file.candidates != null && file.candidates.Length == 78 ? file : null;
            }
            catch (Exception) { return null; }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);

        private static Bounds TransformBounds(Matrix4x4 matrix, Bounds bounds)
        {
            Vector3 x = matrix.MultiplyVector(Vector3.right * bounds.extents.x);
            Vector3 y = matrix.MultiplyVector(Vector3.up * bounds.extents.y);
            Vector3 z = matrix.MultiplyVector(Vector3.forward * bounds.extents.z);
            return new Bounds(matrix.MultiplyPoint3x4(bounds.center), new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z)) * 2f);
        }

        private static bool TryPrefabBounds(GameObject prefab, AarisExpansionSite site,
            List<MeshFilter> filters, out Bounds footprint)
        {
            footprint = new Bounds(new Vector3(0f, site.height * .5f, 0f),
                new Vector3(site.width, site.height, site.depth));
            if (prefab == null) return false;
            filters.Clear();
            prefab.GetComponentsInChildren(true, filters);
            if (filters.Count == 0 || filters.Count > 128) return false;
            Matrix4x4 root = Matrix4x4.Scale(prefab.transform.localScale) * prefab.transform.worldToLocalMatrix;
            int visibleMeshes = 0;
            foreach (MeshFilter filter in filters)
            {
                if (filter.GetComponent<MeshRenderer>() == null) continue;
                if (filter.sharedMesh == null || filter.sharedMesh.vertexCount == 0) return false;
                Bounds part = TransformBounds(root * filter.transform.localToWorldMatrix, filter.sharedMesh.bounds);
                if (!Finite(part.center) || !Finite(part.size)) return false;
                footprint.Encapsulate(part);
                visibleMeshes++;
            }
            return visibleMeshes > 0 && Finite(footprint.center) && Finite(footprint.size) &&
                footprint.size.x > 0f && footprint.size.y > 0f && footprint.size.z > 0f &&
                footprint.size.x <= 128f && footprint.size.y <= 128f && footprint.size.z <= 128f;
        }

        private static void ProjectFootprint(AarisExpansionSite site, Bounds local, float margin,
            out Vector2 center, out Vector2 half, out float cosine, out float sine)
        {
            cosine = Mathf.Cos(site.yaw * Mathf.Deg2Rad);
            sine = Mathf.Sin(site.yaw * Mathf.Deg2Rad);
            center = new Vector2(site.x + cosine * local.center.x + sine * local.center.z,
                site.z - sine * local.center.x + cosine * local.center.z);
            half = new Vector2(local.extents.x + margin, local.extents.z + margin);
        }

        private static bool InterestsOverlap(List<Rect> interests, Vector2 min, Vector2 max)
        {
            foreach (Rect area in interests)
                if (min.x <= area.xMax && max.x >= area.xMin &&
                    min.y <= area.yMax && max.y >= area.yMin) return true;
            return false;
        }

        private bool AddReservation(Vector2 a, Vector2 b, Vector2 c, string source, List<Rect> interests)
        {
            Vector2 min = Vector2.Min(a, Vector2.Min(b, c));
            Vector2 max = Vector2.Max(a, Vector2.Max(b, c));
            if (!InterestsOverlap(interests, min, max)) return true;
            // A degenerate projection has no road surface area.
            float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            if (Mathf.Abs(area) < .000001f) return true;
            if (reservationTriangles.Count >= MaximumReservationTriangles) return false;
            reservationTriangles.Add(new ReservationTriangle { a = a, b = b, c = c,
                min = min, max = max, source = source });
            return true;
        }

        private bool AddReservationRectangle(Vector2 center, Vector2 half, float yaw,
            string source, List<Rect> interests)
        {
            float cosine = Mathf.Cos(yaw * Mathf.Deg2Rad), sine = Mathf.Sin(yaw * Mathf.Deg2Rad);
            Vector2 right = new Vector2(cosine, -sine) * half.x;
            Vector2 forward = new Vector2(sine, cosine) * half.y;
            Vector2 a = center - right - forward, b = center + right - forward;
            Vector2 c = center + right + forward, d = center - right + forward;
            return AddReservation(a, b, c, source, interests) && AddReservation(a, c, d, source, interests);
        }

        private bool ReservedCorridorBlocks(AarisExpansionSite site, out string source)
        {
            source = "reservation_cache_unavailable";
            if (!reservationsReady || placementFootprints == null ||
                !placementFootprints.TryGetValue(site, out Bounds local)) return true;
            ProjectFootprint(site, local, CorridorMargin, out Vector2 center,
                out Vector2 half, out float cosine, out float sine);
            Vector2 extent = new Vector2(Mathf.Abs(cosine) * half.x + Mathf.Abs(sine) * half.y,
                Mathf.Abs(sine) * half.x + Mathf.Abs(cosine) * half.y);
            Vector2 min = center - extent, max = center + extent;
            foreach (ReservationTriangle triangle in reservationTriangles)
            {
                if (triangle.min.x > max.x || triangle.max.x < min.x ||
                    triangle.min.y > max.y || triangle.max.y < min.y) continue;
                Vector2 a = FootprintPoint(triangle.a - center, cosine, sine);
                Vector2 b = FootprintPoint(triangle.b - center, cosine, sine);
                Vector2 c = FootprintPoint(triangle.c - center, cosine, sine);
                if (!TriangleTouchesBox(a, b, c, half)) continue;
                source = triangle.source;
                rejectedReservationCandidates++;
                return true;
            }
            source = null;
            return false;
        }

        private static Vector2 FootprintPoint(Vector2 relative, float cosine, float sine) =>
            new Vector2(cosine * relative.x - sine * relative.y,
                sine * relative.x + cosine * relative.y);

        // Five-axis 2D SAT: the two house axes and the three road-edge normals.
        // Real triangle overlap avoids rejecting the empty middle of a curved
        // road's broad bounds. No arrays, mesh reads or allocations per candidate.
        private static bool TriangleTouchesBox(Vector2 a, Vector2 b, Vector2 c, Vector2 half)
        {
            Vector2 min = Vector2.Min(a, Vector2.Min(b, c));
            Vector2 max = Vector2.Max(a, Vector2.Max(b, c));
            if (min.x > half.x || max.x < -half.x || min.y > half.y || max.y < -half.y) return false;
            return !EdgeSeparates(a, b, a, b, c, half) &&
                !EdgeSeparates(b, c, a, b, c, half) && !EdgeSeparates(c, a, a, b, c, half);
        }

        private static bool EdgeSeparates(Vector2 start, Vector2 end,
            Vector2 a, Vector2 b, Vector2 c, Vector2 half)
        {
            Vector2 edge = end - start, axis = new Vector2(-edge.y, edge.x);
            float radius = half.x * Mathf.Abs(axis.x) + half.y * Mathf.Abs(axis.y);
            float pa = Vector2.Dot(a, axis), pb = Vector2.Dot(b, axis), pc = Vector2.Dot(c, axis);
            return Mathf.Min(pa, Mathf.Min(pb, pc)) > radius || Mathf.Max(pa, Mathf.Max(pb, pc)) < -radius;
        }

        // A blocked interactive house should not simply disappear.
        // Search deterministic nearby foundations while preserving all terrain,
        // slope, vegetation, and physical-collider requirements. This runs only
        // once at scene load, never in the mobile streaming hot path.
        private bool TryRelocateInteractiveSite(AarisExpansionSite site,
            Terrain[] terrains, out float elevation)
        {
            float originalX = site.x, originalZ = site.z;
            elevation = 0f;
            foreach (Vector2 offset in RelocationOffsets)
            {
                site.x = originalX + offset.x;
                site.z = originalZ + offset.y;
                if (!CoordinatesValid(site) ||
                    ReservedCorridorBlocks(site, out _) ||
                    !TryGround(site, terrains, out _, out float candidateY) ||
                    !ArchitectureGroundMatches(site, terrains, candidateY) ||
                    TreesBlock(site, terrains) || CollidersBlock(site, candidateY))
                    continue;
                elevation = candidateY;
                Debug.Log("AARIS_INTERACTIVE_HOUSE_SAFE_RELOCATION " + site.name +
                    " from (" + originalX.ToString("F1") + "," +
                    originalZ.ToString("F1") + ") to (" +
                    site.x.ToString("F1") + "," + site.z.ToString("F1") + ")");
                return true;
            }
            site.x = originalX;
            site.z = originalZ;
            return false;
        }

        // Android-only caller runs in the existing single placement coroutine.
        // At most one candidate's height/slope/tree/physics checks occur before
        // each yield. All original candidates and checks remain identical.
        // A cancelled coroutine restores the original site coordinates.
        private IEnumerator RelocateInteractiveSiteAcrossFrames(
            AarisExpansionSite site, Terrain[] terrains)
        {
            float originalX = site.x, originalZ = site.z;
            relocationSucceeded = false;
            relocationElevation = 0f;
            bool committed = false;
            try
            {
                foreach (Vector2 offset in RelocationOffsets)
                {
                    site.x = originalX + offset.x;
                    site.z = originalZ + offset.y;
                    if (CoordinatesValid(site) &&
                        !ReservedCorridorBlocks(site, out _) &&
                        TryGround(site, terrains, out _, out float candidateY) &&
                        ArchitectureGroundMatches(site, terrains, candidateY) &&
                        !TreesBlock(site, terrains) &&
                        !CollidersBlock(site, candidateY))
                    {
                        relocationElevation = candidateY;
                        relocationSucceeded = true;
                        committed = true;
                        Debug.Log("AARIS_INTERACTIVE_HOUSE_SAFE_RELOCATION " + site.name +
                            " from (" + originalX.ToString("F1") + "," +
                            originalZ.ToString("F1") + ") to (" +
                            site.x.ToString("F1") + "," + site.z.ToString("F1") + ")");
                        yield break;
                    }
                    // The next candidate belongs to the next rendered frame.
                    // This is a bounded 12-frame search, not a per-frame scan.
                    yield return null;
                }
            }
            finally
            {
                if (!committed)
                {
                    site.x = originalX;
                    site.z = originalZ;
                }
            }
        }

        private static bool CoordinatesValid(AarisExpansionSite site)
        {
            return !(float.IsNaN(site.x) || float.IsNaN(site.z) ||
                float.IsInfinity(site.x) || float.IsInfinity(site.z) ||
                float.IsNaN(site.yaw) || float.IsInfinity(site.yaw) ||
                float.IsNaN(site.groundReferenceY) || float.IsInfinity(site.groundReferenceY) ||
                Mathf.Abs(site.x) > 965f || Mathf.Abs(site.z) > 965f ||
                float.IsNaN(site.width) || float.IsNaN(site.depth) || float.IsNaN(site.height) ||
                float.IsInfinity(site.width) || float.IsInfinity(site.depth) ||
                float.IsInfinity(site.height) ||
                site.width < 2f || site.depth < 2f || site.height < 2f ||
                site.width > 50f || site.depth > 50f || site.height > 50f);
        }

        // Conservative projected extents of the rotated footprint, shared by
        // foundation samples and native-tree clearance. This handles 90-degree
        // watchtowers and arbitrary future yaw values on multi-tile seams.
        private static void FootprintHalfExtents(AarisExpansionSite site, float margin,
            out float halfX, out float halfZ)
        {
            float yaw = site.yaw * Mathf.Deg2Rad;
            float cos = Mathf.Abs(Mathf.Cos(yaw));
            float sin = Mathf.Abs(Mathf.Sin(yaw));
            halfX = (site.width * cos + site.depth * sin) * 0.5f + margin;
            halfZ = (site.width * sin + site.depth * cos) * 0.5f + margin;
        }

        private static bool TryTerrainAt(float x, float z, Terrain[] all,
            out Terrain terrain, out float height)
        {
            foreach (Terrain t in all)
            {
                if (t == null || t.terrainData == null) continue;
                Vector3 origin = t.transform.position, size = t.terrainData.size;
                if (x < origin.x || x > origin.x + size.x ||
                    z < origin.z || z > origin.z + size.z) continue;
                terrain = t;
                // Terrain.SampleHeight uses world XZ coordinates but its origin
                // treatment can be misread. Explicitly sample TerrainData in
                // normalized tile coordinates and add its transform Y once.
                height = origin.y + t.terrainData.GetInterpolatedHeight(
                    (x - origin.x) / size.x, (z - origin.z) / size.z);
                return true;
            }
            terrain = null;
            height = 0f;
            return false;
        }

        private bool ArchitectureGroundMatches(AarisExpansionSite site, Terrain[] all, float centerY)
        {
            AarisExpansionCatalog.ArchitectureSite authored = activeCatalog != null
                ? activeCatalog.ResolveArchitectureSite(site.name) : null;
            if (authored == null) return true;
            Vector3[] profile = authored.groundProfile;
            if (authored.prefab == null || profile == null || profile.Length < 6 || profile.Length > 12)
                return false;
            Quaternion yaw = Quaternion.Euler(0f, site.yaw, 0f);
            for (int i = 0; i < profile.Length; i++)
            {
                Vector3 sample = profile[i];
                Vector3 offset = yaw * new Vector3(sample.x, 0f, sample.z);
                if (float.IsNaN(sample.y) || float.IsInfinity(sample.y) ||
                    !TryTerrainAt(site.x + offset.x, site.z + offset.z, all, out _, out float ground) ||
                    Mathf.Abs((ground - centerY) - sample.y) > .08f)
                    return false;
            }
            return true;
        }

        private static bool TryGround(AarisExpansionSite site, Terrain[] all,
            out Terrain support, out float elevation)
        {
            support = null;
            elevation = 0f;
            if (!TryTerrainAt(site.x, site.z, all, out support, out elevation) ||
                elevation <= SeaLevel + 2f ||
                Mathf.Abs(elevation - site.groundReferenceY) > MaxGroundDeviation)
                return false;

            Vector3 tpos = support.transform.position;
            Vector3 size = support.terrainData.size;
            float nx = (site.x - tpos.x) / size.x;
            float nz = (site.z - tpos.z) / size.z;
            if (support.terrainData.GetSteepness(nx, nz) > MaxSlopeDegrees)
                return false;

            FootprintHalfExtents(site, ObstacleMargin, out float halfX, out float halfZ);
            for (int xi = -1; xi <= 1; xi++)
                for (int zi = -1; zi <= 1; zi++)
                {
                    if (!TryTerrainAt(site.x + xi * halfX,
                        site.z + zi * halfZ, all, out _, out float testY) ||
                        Mathf.Abs(testY - elevation) > MaxFoundationSlope)
                        return false;
                }
            return true;
        }

        private bool TreesBlock(AarisExpansionSite site, Terrain[] all)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var profilerScope = k_TreeClearance.Auto();
#endif
            // A footprint on the seam between native tiles must check trees
            // from BOTH tiles, not only the tile containing its centre.
            FootprintHalfExtents(site, VegetationMargin, out float hx, out float hz);
            foreach (Terrain terrain in all)
            {
                if (terrain == null || terrain.terrainData == null ||
                    !treeCache.TryGetValue(terrain, out AarisTreeClearanceIndex trees))
                    continue;
                Vector3 basePoint = terrain.transform.position;
                Vector3 tileSize = terrain.terrainData.size;
                if (site.x + hx + 3.8f < basePoint.x ||
                    site.x - hx - 3.8f > basePoint.x + tileSize.x ||
                    site.z + hz + 3.8f < basePoint.z ||
                    site.z - hz - 3.8f > basePoint.z + tileSize.z)
                    continue;
                // The complete tile snapshot includes trees from both sides
                // of seams. Query only intersecting cells; every candidate is
                // still tested against the exact original clearance predicate.
                if (trees.Blocks(site.x, site.z, hx, hz)) return true;
            }
            return false;
        }

        private static int TreeInterestCell(float coordinate) =>
            Mathf.FloorToInt(coordinate / TreeInterestCellMetres);

        private static long TreeInterestKey(int x, int z) =>
            ((long)x << 32) | (uint)z;

        private void BuildTreeInterestCells(AarisExpansionPlan plan)
        {
            treeInterestCells.Clear();
            foreach (AarisExpansionSite site in plan.sites)
            {
                if (site == null || !CoordinatesValid(site)) continue;
                FootprintHalfExtents(site, VegetationMargin,
                    out float halfX, out float halfZ);
                // Existing relocation tries +/-18m and +/-26m along each
                // axis. Expand the initial envelope by the maximum per-axis
                // displacement and the maximum width-based tree margin.
                float relocation = site.interactive
                    ? MaximumInteractiveRelocationAxis : 0f;
                float xRange = halfX + MaximumTreeClearanceMargin + relocation;
                float zRange = halfZ + MaximumTreeClearanceMargin + relocation;
                int minX = TreeInterestCell(site.x - xRange);
                int maxX = TreeInterestCell(site.x + xRange);
                int minZ = TreeInterestCell(site.z - zRange);
                int maxZ = TreeInterestCell(site.z + zRange);
                for (int x = minX; x <= maxX; x++)
                    for (int z = minZ; z <= maxZ; z++)
                        treeInterestCells.Add(TreeInterestKey(x, z));
            }
        }

        private bool CollidersBlock(AarisExpansionSite site, float y)
        {
            if (placementFootprints == null || !placementFootprints.TryGetValue(site, out Bounds local))
                return true;
            Quaternion rotation = Quaternion.Euler(0f, site.yaw, 0f);
            // Include the actual pitched roof, entry aprons and prefab scale,
            // rather than assuming the plan's old wall width/height is complete.
            Vector3 half = local.extents + new Vector3(ObstacleMargin, .3f, ObstacleMargin);
            Vector3 center = new Vector3(site.x, y - .025f, site.z) + rotation * local.center;
            // Physics.OverlapBox omits disabled distant walls and houses.
            // Conservative streamed bounds prevent invisible intersections;
            // existing safe relocation may search alternative foundations.
            if (nearbyColliderBounds != null &&
                nearbyColliderBounds.HasPotentialInactiveObstacle(center, half, rotation))
                return true;
            int n = Physics.OverlapBoxNonAlloc(center, half, obstacles,
                rotation, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Collider[] candidates = obstacles;
            if (n >= obstacles.Length)
            {
                // NonAlloc saturation is not proof that a planned site is blocked:
                // the first 96 unordered hits can all be terrain/low foundations
                // that the filter below intentionally ignores. Expansion placement
                // runs only during setup, so resolve the rare overflow completely.
                candidates = Physics.OverlapBox(center, half, rotation,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                n = candidates.Length;
            }
            for (int i = 0; i < n; i++)
            {
                Collider collider = candidates[i];
                if (collider == null || collider is TerrainCollider) continue;
                // A low foundation/floor surface does not obstruct an upright house;
                // walls, vehicles, rocks, existing structures and NPCs do.
                if (collider.bounds.max.y < y + 0.1f) continue;
                return true;
            }
            return false;
        }
    }
}
