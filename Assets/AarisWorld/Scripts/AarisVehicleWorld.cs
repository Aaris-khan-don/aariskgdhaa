using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Unity.Profiling;

namespace Aaris.MapReview
{
    // A single construction owns these four authored identities. This value
    // never survives in a static cache or retains a streamed-out hierarchy.
    // Facing and tyre grounding still measure the current wheel geometry.
    internal readonly struct AarisResolvedVehicleWheels
    {
        internal readonly Transform Root, FrontLeft, FrontRight, RearLeft, RearRight;

        internal AarisResolvedVehicleWheels(Transform root, Transform fl,
            Transform fr, Transform rl, Transform rr)
        {
            Root = root; FrontLeft = fl; FrontRight = fr;
            RearLeft = rl; RearRight = rr;
        }

        internal bool IsFor(Transform root) => root != null && Root == root;

        internal Transform this[int index]
        {
            get
            {
                switch (index)
                {
                    case 0: return FrontLeft;
                    case 1: return FrontRight;
                    case 2: return RearLeft;
                    case 3: return RearRight;
                    default: return null;
                }
            }
        }
    }

    [Serializable]
    internal sealed class AarisVehiclePoint
    {
        public string id, kind, district, origin;
        public float x, y, z, yaw;
        // Local metres from the shared reservation/bike marker to the
        // drivable shoulder. Garage points and older manifests default to zero.
        public float parkingRight, parkingForward;

        internal Vector3 ParkingPosition(Quaternion heading)
        {
            var marker = new Vector3(x, y, z);
            if (kind == "roadside" && Mathf.Abs(parkingRight) <= 6f && Mathf.Abs(parkingForward) <= 7f)
                return marker + heading * new Vector3(parkingRight, 0f, parkingForward);
            return marker;
        }
    }

    [Serializable]
    internal sealed class AarisVehiclePointsFile
    {
        public int schema, sizeMetres, hubCount, roadsideCount;
        public AarisVehiclePoint[] candidates;
    }

    // Cars and parked motorcycles both consume the same authored road plan.
    // Coalesce their Android reads into ONE in-flight Unity resource request.
    // Editor tools retain synchronous Resources.Load and untouched source JSON.
    internal static class AarisVehiclePointManifest
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        private static ResourceRequest pending;
        private static TextAsset cached;
        private static AarisVehiclePointsFile parsedPoints;

        internal static TextAsset AndroidCached => cached;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            pending = null;
            cached = null;
            parsedPoints = null;
        }

        internal static IEnumerator LoadAndroidAsync()
        {
            if (cached != null) yield break;
            if (pending == null)
            {
                pending = Resources.LoadAsync<TextAsset>(
                    "AarisVehicles/vehicle_candidates");
                // These are gameplay road positions, not optional decoration:
                // let their tiny document load ahead of cosmetic model imports.
                pending.priority = 0;
            }
            yield return pending;
            if (cached == null) cached = pending.asset as TextAsset;
        }
#endif

        internal static AarisVehiclePointsFile ReadPoints(TextAsset asset)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Only cache the immutable manifest shared by the two Android loaders.
            if (cached != null && asset == cached)
                return parsedPoints ??= JsonUtility.FromJson<AarisVehiclePointsFile>(asset.text);
#endif
            return JsonUtility.FromJson<AarisVehiclePointsFile>(asset.text);
        }
    }

    [Serializable]
    internal sealed class AarisVehicleType
    {
        public string id, modelResource, wheelResource;
        public string authoredModelResource, authoredWheelResource;
        // Optional lighter verified body if the primary authored import is
        // unavailable on a constrained/device-specific Unity importer.
        public string fallbackAuthoredModelResource;
        public int weight;
        public float maxSpeedMetres, massKg;
        // Vehicle-class size limits in real-world metres, relative to the
        // 1.78 m player and the 4.7 m roadside parking clearance. Uniform
        // source scaling retains each authored model's true aspect ratio.
        public float referenceWidthMetres, referenceLengthMetres;
        // Declarative physics profiles; unconfigured values fall back safely.
        public string drivetrain;
        public float tyreGripScale, suspensionScale, steeringScale;
        // Optional per-archetype suspension stroke. Zero in older catalogues
        // means neutral 1.0 so older offline saves keep their ride height.
        public float suspensionTravelScale;
        // Opt-in for imported car AND wheel prefabs with valid URP Lit PBR materials.
        // Legacy Kenney models still use the shared atlas and unchanged art budget.
        public bool preserveAuthoredUrpMaterials;
        // Runtime-only: some higher-fidelity FBXs include four separate wheel
        // objects. They are detached and driven by the existing WheelColliders.
        [NonSerialized] public bool useEmbeddedAuthoredWheels;
        // OBJ bodies with verified geometry can keep the existing dedicated
        // WheelCollider visuals while their source materials are converted once
        // to shared URP Lit materials. No per-instance/per-frame materials.
        [NonSerialized] public bool convertAuthoredBodyMaterials;

        // Object.name creates a managed string on each native read. The
        // catalogue and shared material names are immutable for this match.
        // Keep the lookup on the runtime type, never across scene reloads.
        [NonSerialized] private Dictionary<Material, string> slotLabels;

        internal string SlotLabel(Material material)
        {
            if (slotLabels == null) slotLabels = new Dictionary<Material, string>(24);
            if (!slotLabels.TryGetValue(material, out string label))
            {
                label = material.name;
                slotLabels.Add(material, label);
            }
            return label;
        }

        // Paint already looked up most of these immutable names. Scan the
        // live slots after wheel removal, without retaining any renderer.
        internal int FindGlazingSlot(List<Material> slots, string expected)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                Material material = slots[i];
                if (material != null && SlotLabel(material) == expected) return i;
            }
            return -1;
        }
    }

    [Serializable]
    internal sealed class AarisVehicleTypesFile
    {
        public AarisVehicleType[] vehicles;
    }

    internal sealed class AarisVehicleRecord
    {
        public AarisVehiclePoint point;
        public AarisVehicleType type;
        public Vector3 position;
        public Quaternion rotation;
        public AarisVehicleMotor visible;
        public GameObject builtBody, builtWheels;
        public Bounds builtBounds;
        public float nextProbe;
        // Time.unscaledTime deadlines only apply to the current session.
        // Keep the serialized layout identical in the Editor and the Android player.
        [NonSerialized] internal float residentModelDueAt = -1f;
        public bool previouslySpawned;
        // Stored across a streamed-out vehicle instance, just like position
        // and orientation. A collision must not magically repair after 160m.
        public float damage01;
        // Rotate the one nearby fallback position only after a failed spawn.
        public int failedSpawnProbes;
    }

    /// <summary>
    /// Match-seeded vehicles. The pre-baked 45 garage nodes + reviewed
    /// roadside candidates are deliberately chosen across 500m sectors.
    /// Collider checks occur ONLY close to the player, while the existing
    /// AarisNearbyColliders has activated nearby buildings and bridges.
    /// </summary>
    [DefaultExecutionOrder(-70), DisallowMultipleComponent]
    public sealed class AarisVehicleWorld : MonoBehaviour
    {
#if UNITY_EDITOR && ENABLE_MONO
        internal static readonly string[] FirstBuildMethods =
        {
            nameof(Build), nameof(TryFitVehicle), nameof(FinishVehicle), nameof(PaintVerifiedBodySlots),
            nameof(FitAuthoredGlazing), nameof(BindVehicle), nameof(TryReuseParkedVehicle),
            nameof(AlignEmbeddedTyresToRoad), nameof(TryGetAuthoredLampBodyBounds),
            nameof(EnsureBrakeCaliperResources), nameof(TryGetVisualBoundsLocal),
            nameof(ResolveEmbeddedWheels), nameof(FaceEmbeddedVehicleForward)
        };
#endif

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_VehicleBuild =
            new ProfilerMarker("Aaris.Streaming.VehicleBuild");
        // Android can fit the hidden body a frame or more before Build.
        // Placement also runs for rejected sites and parked-car reuse.
        private static readonly ProfilerMarker k_VehiclePlacement =
            new ProfilerMarker("Aaris.Streaming.VehiclePlacement");
        private static readonly ProfilerMarker k_VehicleFit =
            new ProfilerMarker("Aaris.Streaming.VehicleFit");
        private static readonly ProfilerMarker k_VehicleFinish =
            new ProfilerMarker("Aaris.Streaming.VehicleFinish");
        private static readonly ProfilerMarker k_VehicleReuse =
            new ProfilerMarker("Aaris.Streaming.VehicleReuse");
#endif
        // Long enough to reveal parked cars before the player reaches them;
        // the 10-car active cap and 2GB Android spawn budget stay unchanged.
        private const float LoadRadius = 105f;
        private const float AuthoredPrewarmRadius = 150f;
        private const float UnloadRadius = 160f;
        private const float SeaLevel = -38.07552f;
        private const int TargetVehicles = 44;
        private const int MaximumNearbyVehicles = 10;
        private const int MaximumParkedCache = 4;
        private const float ParkedCacheLifetime = 30f;

        private struct ParkedVehicle
        {
            internal AarisVehicleMotor motor;
            internal AarisVehicleType type;
            internal GameObject body, wheels;
            internal Bounds bounds;
            internal float expiresAt;
        }

        private readonly List<ParkedVehicle> parkedCache =
            new List<ParkedVehicle>(MaximumParkedCache);
        internal static AarisVehicleWorld ActiveWorld { get; private set; }
        private int parkedCacheLimit = MaximumParkedCache;
        private float parkedCacheAllowedAt;
        private bool lowMemoryPending;
        internal int FreshVehicleBuilds { get; private set; }
        internal int ReusedVehicleBuilds { get; private set; }
        internal int ParkedCacheCount => parkedCache.Count;
        private readonly List<AarisVehicleRecord> plans = new List<AarisVehicleRecord>(TargetVehicles);
        private RaycastHit[] rayHits = new RaycastHit[24];
        private readonly Collider[] collisionHits = new Collider[40];
        private Transform player;
        private AarisNearbyColliders nearbyColliders;
        internal AarisNearbyColliders ExplosionCover => nearbyColliders;
        // Reuse the four native terrain components across repeated five-ray
        // vehicle support checks; re-query active terrains only on a rare miss.
        private Terrain[] terrainCache;
        private float nextTerrainRefresh;
        private float nextPoll;
        private VehicleBuildWindow buildWindow;

        // A poll may have two ready cars, even on the first frame after
        // a move. Carry the remaining work across one frame without opening
        // a new 300 ms window or keeping a stale bay, motor or parking victim.
        private struct VehicleBuildWindow
        {
            private float deadline;
            private int probesSpent, unloadsSpent;
            internal bool Resumed { get; private set; }
            internal bool attempted;

            internal void Begin(float now, ref float nextPoll, ref int probes, ref int unloaded)
            {
                attempted = false;
                Resumed = now < deadline;
                if (Resumed)
                {
                    probes = probesSpent;
                    unloaded = unloadsSpent;
                    nextPoll = deadline;
                }
                deadline = 0f;
            }

            internal bool YieldIfAttempted(int limit, float now, ref float nextPoll, int probes, int unloaded)
            {
                if (!attempted) return false;
                if (!Resumed && limit > 1)
                {
                    probesSpent = probes;
                    unloadsSpent = unloaded;
                    deadline = nextPoll;
                    nextPoll = now;
                }
                return true;
            }
        }
#if UNITY_ANDROID && !UNITY_EDITOR
        // Prediction is ONLY a low-priority vehicle FBX prefetch hint.
        // Spawn/unload distance, physical gameplay and original art stay unchanged.
        private const float VehiclePrewarmLeadSeconds = 1f;
        private const float VehiclePrewarmMaxSpeedMetresPerSecond = 32f;
        private const float VehiclePrewarmTeleportSpeedMetresPerSecond = 45f;
        private Vector3 previousPrewarmPosition;
        private float previousPrewarmTime;
        private bool hasPrewarmSample;
#endif
        private uint randomState;
        private AarisVehicleType[] vehicleTypes;
        private GameObject[] prefabs;
        private int[] remainingWeights;
        private int remainingPicks;
        private GameObject[] wheelPrefabs;
        // Keep verified lightweight art available if an imported FBX later
        // turns out to have broken/empty wheel or body geometry on device.
        private GameObject[] safeBodyPrefabs;
        private GameObject[] safeWheelPrefabs;
        // High-detail authored bodies are prewarmed asynchronously only when
        // the player approaches a planned car. This preserves the exact same
        // visuals while avoiding five multi-megabyte FBX loads during boot.
        private ResourceRequest[] authoredBodyRequests;
        private Coroutine[] authoredBodyMaterialPrewarms;
#if UNITY_ANDROID && !UNITY_EDITOR
        private struct StagedBody
        {
            public GameObject source;
            public bool embedded;
        }
        private StagedBody[] stagedBodies;
        // The completed body request prevents a second import while its wheels load.
        private ResourceRequest[] authoredWheelRequests;
        private GameObject[] authoredBodiesAwaitingWheels;
#endif
        private enum BodyImportStage : byte { Primary, WaitingForFallback, Fallback }
        private BodyImportStage[] bodyImportStages;
        private bool[] authoredBodyResolved;
        private int validModels;
        private Material paletteMaterial;
        private Material wheelPaletteMaterial;
        // Scene-shared lamp materials. At most ten streamed cars use these
        // exact instances; never allocate one material for every vehicle.
        private Material headlampGlassMaterial, headlampOnMaterial;
        private Material taillampGlassMaterial, brakeLampMaterial;
        private Material reverseLampMaterial;
        // One chamfered mesh + one dark bezel material for the entire match.
        // Individual car lenses use MeshFilter.sharedMesh rather than toy
        // cubes (with default Colliders) or per-instance mesh allocations.
        private Mesh sharedLampLensMesh;
        private Material lampBezelMaterial;
        private Mesh sharedBrakeCaliperMesh;
        private Material sharedBrakeCaliperMaterial;
        // One scene-owned URP mark material shared by both rear trails on
        // every streamed car, instead of allocating one material per wheel.
        private Material skidMarkMaterial;
        // One shared URP particle shader material for occupied-car exhaust;
        // the parked 44-car world plan allocates no particle systems.
        private Material exhaustMaterial;
        // Convert each imported source material once, then share it across all
        // streamed instances. This preserves PBR texture subassets without
        // per-car material duplication on low-memory Android devices.
        private readonly Dictionary<Material, Material> authoredMaterialCache =
            new Dictionary<Material, Material>(48);
        // Unmodified originals are borrowed. Keep them out of the list of
        // runtime conversions destroyed with this world.
        private readonly HashSet<Material> originalMaterials = new HashSet<Material>();
        // The vendor FBXs repeat identical wheel materials under .001/.002
        // names. Share only fully equivalent sources of the same surface kind;
        // source names, renderer property blocks and mesh slots stay independent.
        private readonly List<Material> sharedWheelSources = new List<Material>(12);
        private readonly List<Material> sharedWheelMaterials = new List<Material>(12);
        private readonly List<int> sharedWheelKinds = new List<int>(12);
        // Nonalloc native component scans are reused across nearby car spawns.
        private readonly List<Collider> buildColliders = new List<Collider>(48);
        private readonly List<Renderer> buildRenderers = new List<Renderer>(48);
        private readonly List<Material> buildMaterialSlots = new List<Material>(8);
        [ThreadStatic] private static MaterialPropertyBlock paintBlock;
        // All fallback submeshes point to one existing scene-owned URP material.
        private readonly Dictionary<int, Material[]> paletteSlotLayouts =
            new Dictionary<int, Material[]>();
        // Instantiate/Destroy of a complete car can spike a 2 GB Android frame.
        // Bound structural changes per 300 ms poll; retain all 44 authored plans.
#if UNITY_ANDROID && !UNITY_EDITOR
        private bool paceVehicleTransitions;
        private AarisVehicleRecord waitingForPlacement;
        private float retryBodyPreparationAt;
#endif
        private int spawnBudgetPerPoll = 2;
        private int unloadBudgetPerPoll = 4;
        // Even a failed spawn has up to five ground rays + one box overlap.
        // Limit physics probes as well as successful Instantiate operations.
        private int spawnProbeBudgetPerPoll = 8;
#if UNITY_ANDROID && !UNITY_EDITOR
        // A single rejected parking spot can run several native physics queries.
        // Budget later probes by elapsed CPU wall-clock, not only attempt count.
        // Keep the first attempt per poll so streaming never starves.
        private const double AndroidSpawnProbeSliceSeconds = 0.0015d;
#endif
        // Heavy authored FBXs can each occupy several megabytes once Unity
        // expands mesh/material data. Bound simultaneous async imports so
        // low-RAM phones never stack six vehicle bodies in one memory spike.
        private int maxConcurrentAuthoredLoads = 2;

        // Unity 6 can prepare one immutable vehicle body away from the actual
        // 105 m visibility transition. The clone stays under an inactive root,
        // so this changes neither visible car count nor physics. Full parked-car
        // reuse still wins; this only removes the cold hierarchy clone from the
        // common pool-miss spawn frame on constrained Android devices.
        private const float PreparedBodyLifetimeSeconds = 12f;
        private const float AsyncVehicleIntegrationBudgetMs = 1f;
        private AsyncInstantiateOperation<GameObject> preparedBodyOperation;
        private GameObject preparedBodyClone, preparedBodySource;
        private GameObject preparedBodyStagingRoot;
        private float preparedBodyExpiresAt;
        private float preparedBodyStartedAt;
        private bool preparedNearObserver;
        private Vector3 lastPreparationPosition;
        private const float PreparationRearmDistance = 8f;
        private float previousAsyncInstantiateIntegrationMs;
        private bool asyncInstantiateBudgetOverridden;
        internal int AsyncPreparedBodyStarts { get; private set; }
        internal int AsyncPreparedBodyConsumes { get; private set; }

        // Bounds in VEHICLE-LOCAL coordinates, not Unity Renderer.bounds (which
        // rotates with road heading). A 90-degree parked sedan must not be
        // interpreted as a sideways FBX and rotated a second time.
        // Evaluated once when a model spawns; never on the frame hot path.
        // Palette-only vehicle paths do not need to deserialize source
        // materials just to discover how many renderer slots exist. Reading
        // Renderer.sharedMaterials can force Unity to hydrate a damaged/stale
        // material reference and has crashed the Linux Editor natively. Mesh
        // topology is the authoritative slot count and is safe to query here.
        internal static int VisualSubmeshCount(Renderer renderer)
        {
            if (renderer == null) return 1;
            if (renderer is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
                return Mathf.Max(1, skinned.sharedMesh.subMeshCount);
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            return filter != null && filter.sharedMesh != null
                ? Mathf.Max(1, filter.sharedMesh.subMeshCount) : 1;
        }

        // Renderer components alone do not prove the imported car can be seen.
        // Fail safely if its only meshes are disabled, inactive or forced off.
        private static bool HasRenderableVehicleBody(IReadOnlyList<Renderer> renderers)
        {
            for (int i = 0; i < renderers.Count; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || !renderer.enabled ||
                    renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy)
                    continue;
                if (renderer is SkinnedMeshRenderer skinned &&
                    skinned.sharedMesh != null && skinned.sharedMesh.vertexCount > 0)
                    return true;
                if (renderer is MeshRenderer)
                {
                    var filter = renderer.GetComponent<MeshFilter>();
                    if (filter != null && filter.sharedMesh != null &&
                        filter.sharedMesh.vertexCount > 0)
                        return true;
                }
            }
            return false;
        }

        // Imported FBX wheel transforms may have valid bounds while their
        // renderer is disabled, forced off, inactive, or missing real geometry.
        // Validate only once at car creation; never query art per physics frame.
        // Per imported car these queries run for each wheel and the authored
        // material preflight. Reuse results, not one Renderer[] per wheel.
        [ThreadStatic] private static List<Renderer> validationRenderers;
        [ThreadStatic] private static List<Material> validationMaterials;

        internal static bool HasRenderableWheelGeometry(Transform wheelRoot)
        {
            if (wheelRoot == null || !wheelRoot.gameObject.activeInHierarchy)
                return false;
            List<Renderer> renderers = validationRenderers;
            if (renderers == null)
                validationRenderers = renderers = new List<Renderer>(12);
            try
            {
                renderers.Clear();
                wheelRoot.GetComponentsInChildren<Renderer>(true, renderers);
                return HasRenderableVehicleBody(renderers);
            }
            finally
            {
                // Streamed-out wheel meshes must not remain referenced after
                // an early return or failed native renderer query.
                renderers.Clear();
            }
        }

        internal static bool TryGetVisualBoundsLocal(Transform localSpace, out Bounds combined)
        {
            return TryGetVisualBoundsLocal(localSpace, localSpace, out combined);
        }

        // Bounds fitting can execute repeatedly for the same newly imported
        // vehicle and each of its wheels. Unity 6 can fill caller-owned lists
        // instead of allocating two new component arrays on every query.
        // Unity scene APIs run on the main thread, but thread-local storage
        // additionally prevents callers on separate threads sharing buffers.
        [ThreadStatic] private static List<MeshFilter> visualBoundsFilters;
        [ThreadStatic] private static List<SkinnedMeshRenderer> visualBoundsSkins;

        // Measure one imported subtree directly in another transform's axes.
        // Project source mesh bounds once, never a world-aligned bounding box.
        internal static bool TryGetVisualBoundsLocal(Transform localSpace,
            Transform subtree, out Bounds combined)
        {
            combined = new Bounds();
            if (localSpace == null || subtree == null) return false;
            bool found = false;
            Matrix4x4 toLocal = localSpace.worldToLocalMatrix;
            List<MeshFilter> filters = visualBoundsFilters;
            if (filters == null)
                visualBoundsFilters = filters = new List<MeshFilter>(24);
            List<SkinnedMeshRenderer> skins = visualBoundsSkins;
            if (skins == null)
                visualBoundsSkins = skins = new List<SkinnedMeshRenderer>(4);
            try
            {
                filters.Clear();
                subtree.GetComponentsInChildren<MeshFilter>(true, filters);
                foreach (var filter in filters)
                {
                    if (filter == null) continue;
                    // Read each native mesh reference once per query. A streamed
                    // model can replace its mesh before the next fit.
                    Mesh mesh = filter.sharedMesh;
                    if (mesh == null || mesh.vertexCount == 0) continue;
                    // Imported FBXs can contain disabled helper/LOD meshes that
                    // are much larger than the visible shell. Fitting collider,
                    // lamps and wheels to those hidden bounds makes cars tiny or
                    // apparently float. Measure only actual rendered geometry.
                    var renderer = filter.GetComponent<MeshRenderer>();
                    if (renderer == null || !renderer.enabled ||
                        renderer.forceRenderingOff ||
                        !renderer.gameObject.activeInHierarchy) continue;
                    AccumulateLocalBounds(mesh.bounds,
                        toLocal * filter.transform.localToWorldMatrix,
                        ref combined, ref found);
                }
                skins.Clear();
                subtree.GetComponentsInChildren<SkinnedMeshRenderer>(true, skins);
                foreach (var skinned in skins)
                {
                    if (skinned == null || !skinned.enabled || skinned.forceRenderingOff ||
                        !skinned.gameObject.activeInHierarchy) continue;
                    Mesh skinMesh = skinned.sharedMesh;
                    if (skinMesh == null || skinMesh.vertexCount == 0) continue;
                    AccumulateLocalBounds(skinned.localBounds,
                        toLocal * skinned.transform.localToWorldMatrix,
                        ref combined, ref found);
                }
                return found;
            }
            finally
            {
                // Do not retain retired imported meshes, skins or GameObjects
                // after stream-out, including an exceptional native query.
                filters.Clear();
                skins.Clear();
            }
        }

        // All geometry measured during fitting belongs to one direct child.
        // A positive uniform scale preserves its projected extrema, even if
        // the model pivot is offset or its local axes have been rotated.
        internal static Bounds ScaleVehicleBounds(Bounds measured, Vector3 pivot, float factor)
        {
            return new Bounds(pivot + (measured.center - pivot) * factor, measured.size * factor);
        }

        private static void AccumulateLocalBounds(Bounds meshBounds, Matrix4x4 toLocal,
            ref Bounds combined, ref bool found)
        {
            Vector3 e = meshBounds.extents;
            Vector3 projected = new Vector3(
                Mathf.Abs(toLocal.m00) * e.x + Mathf.Abs(toLocal.m01) * e.y +
                    Mathf.Abs(toLocal.m02) * e.z,
                Mathf.Abs(toLocal.m10) * e.x + Mathf.Abs(toLocal.m11) * e.y +
                    Mathf.Abs(toLocal.m12) * e.z,
                Mathf.Abs(toLocal.m20) * e.x + Mathf.Abs(toLocal.m21) * e.y +
                    Mathf.Abs(toLocal.m22) * e.z);
            Bounds part = new Bounds(toLocal.MultiplyPoint3x4(meshBounds.center),
                projected * 2f);
            if (!found) { combined = part; found = true; }
            else combined.Encapsulate(part);
        }

        private void Awake()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (AarisMobileStreamingFrameGate.IsConstrainedDevice())
                parkedCacheLimit = 2;
            int memoryMB = SystemInfo.systemMemorySize;
            paceVehicleTransitions = (memoryMB > 0 && memoryMB <= 6144) ||
                AarisMobileStreamingFrameGate.IsConstrainedDevice();
            // Keep nearby vehicle count and the unload distance unchanged.
            if (paceVehicleTransitions) unloadBudgetPerPoll = 1;
            if ((memoryMB > 0 && memoryMB <= 3072) ||
                AarisMobileRuntime.UseConstrainedGpuStreamingBudget())
            {
                spawnBudgetPerPoll = 1;
                spawnProbeBudgetPerPoll = 3;
                maxConcurrentAuthoredLoads = 1;
            }
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetActiveWorld() => ActiveWorld = null;

        private void OnEnable()
        {
            ActiveWorld = this;
            AarisVehicleBlastDamage.Prewarm();
            Application.lowMemory += OnLowMemory;
        }

        private void OnDisable()
        {
            if (ActiveWorld == this) ActiveWorld = null;
            Application.lowMemory -= OnLowMemory;
            CancelBodyMaterialPrewarms();
            // A disabled world cannot pump an operation deliberately waiting
            // for main-thread integration. Cancel it rather than retaining
            // hidden native work or a global integration-budget override.
            ReleasePreparedBodyPreparation(false);
#if UNITY_ANDROID && !UNITY_EDITOR
            DiscardFit();
#endif
        }

        private void OnLowMemory() { lowMemoryPending = true; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer motor)
        {
            if (motor == null || FindFirstObjectByType<AarisVehicleWorld>() != null) return;
            var obj = new GameObject("Aaris 2km Match Vehicles (streamed)");
            var world = obj.AddComponent<AarisVehicleWorld>();
            world.player = motor.transform;
#if UNITY_ANDROID && !UNITY_EDITOR
            // On 4 GB Android or a constrained GPU, avoid synchronously
            // hydrating every fallback car and wheel on the first map frame.
            // This changes resource scheduling, not the car/physics/visual plan.
            if ((SystemInfo.systemMemorySize > 0 &&
                 SystemInfo.systemMemorySize <= 4096) ||
                AarisMobileRuntime.UseConstrainedGpuStreamingBudget())
            {
                world.StartCoroutine(world.SetupAfterBudgetAndroidPrewarm(motor));
                return;
            }
#endif
            if (!world.Setup()) { Destroy(obj); return; }
            AttachSessionAndHud(motor, world);
        }

        private static void AttachSessionAndHud(
            AarisThirdPersonPlayer motor, AarisVehicleWorld world)
        {
            if (motor == null || world == null) return;
            var session = motor.GetComponent<AarisVehicleSession>();
            if (session == null) session = motor.gameObject.AddComponent<AarisVehicleSession>();
            session.Configure(world, motor);
            var hudObject = new GameObject("Aaris Four Arrow Drive HUD");
            var hud = hudObject.AddComponent<AarisVehicleHUD>();
            hud.Configure(session);
        }

        // Keep native results reachable until Setup transfers ownership to
        // the match. A completed ResourceRequest alone does not pin its asset
        // across a low-memory cleanup or remove a later synchronous lookup.
        private sealed class VehiclePreload
        {
            internal readonly Dictionary<string, GameObject> models =
                new Dictionary<string, GameObject>(StringComparer.Ordinal);
            internal AarisVehicleTypesFile definitions { get; set; }
            internal Texture2D palette { get; set; }
        }

        private VehiclePreload preload { get; set; }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator SetupAfterBudgetAndroidPrewarm(AarisThirdPersonPlayer motor)
        {
            // The scene should render before catalogue/mesh integrations begin.
            yield return null;
            // The nearby-bike system can request these same road positions
            // during Start(). Join its in-flight load instead of issuing a
            // second native import or later doing a synchronous lookup.
            yield return AarisVehiclePointManifest.LoadAndroidAsync();
            if (motor == null || player == null) { Destroy(gameObject); yield break; }
            TextAsset preloadedPoints = AarisVehiclePointManifest.AndroidCached;
            yield return null; // keep JSON/native request integration off the next import
            ResourceRequest catalogueRequest =
                Resources.LoadAsync<TextAsset>("AarisVehicles/vehicle_catalog");
            catalogueRequest.priority = 0; // gameplay car types, not scenery
            yield return catalogueRequest;

            TextAsset text = catalogueRequest.asset as TextAsset;
            preload = new VehiclePreload();
            if (text != null)
            {
                AarisVehicleTypesFile definitions = null;
                try { definitions = JsonUtility.FromJson<AarisVehicleTypesFile>(text.text); }
                catch (Exception) { /* Setup() retains authoritative error logging. */ }

                if (definitions != null && definitions.vehicles != null)
                {
                    // One in-flight request, one integration at a time.
                    // Authored high-fidelity FBX prewarm remains proximity-based
                    // and is NEVER added to this startup queue.
                    preload.definitions = definitions;
                    foreach (AarisVehicleType type in definitions.vehicles)
                    {
                        if (type == null || type.weight <= 0 ||
                            type.maxSpeedMetres < 8f || type.maxSpeedMetres > 28f)
                            continue;
                        string[] paths = { type.modelResource, type.wheelResource };
                        foreach (string path in paths)
                        {
                            if (string.IsNullOrEmpty(path) || preload.models.ContainsKey(path))
                                continue;
                            ResourceRequest request;
                            while ((request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(path, AarisMobileStreamingFrameGate.Work.RoadVehicle, due: true)) == null)
                                yield return null;
                            yield return request;
                            preload.models.Add(path, request.asset as GameObject);
                            // Space out Unity main-thread integration and URP
                            // object initialization, even for tiny fallback kits.
                            yield return null;
                        }
                    }
                }
            }

            if (motor == null || player == null) { Destroy(gameObject); yield break; }
            ResourceRequest paletteRequest;
            while ((paletteRequest = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Texture2D>(
                "AarisVehicles/Models/colormap", AarisMobileStreamingFrameGate.Work.RoadVehicle, due: true)) == null)
                yield return null;
            yield return paletteRequest;
            preload.palette = paletteRequest.asset as Texture2D;
            // Setup() performs synchronous reference/material validation even
            // after async prewarm. Reserve a separate optional integration
            // frame so it cannot overlap house and pickup construction.
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RoadVehicle, due: true))
                yield return null;
            // All original validation, authored-asset fallback, car placement,
            // material quality and gameplay rules are still performed here.
            if (motor == null || player == null) { Destroy(gameObject); yield break; }
            using (new AarisMobileStreamingFrameGate.WorkTimer(AarisMobileStreamingFrameGate.Work.RoadVehicle))
            {
                if (!Setup(preloadedPoints, text)) { Destroy(gameObject); yield break; }
                preload = null;
                AttachSessionAndHud(motor, this);
            }
        }
#endif

        // Preserve the original immediate Editor/non-constrained route.
        private bool Setup()
        {
            return Setup(
                Resources.Load<TextAsset>("AarisVehicles/vehicle_candidates"),
                Resources.Load<TextAsset>("AarisVehicles/vehicle_catalog"));
        }

        private bool Setup(TextAsset points, TextAsset catalog)
        {
            // On constrained Android both manifests are preloaded, so do NOT
            // re-open them synchronously after long model prewarm.
            nearbyColliders = FindFirstObjectByType<AarisNearbyColliders>();
            if (points == null || catalog == null)
            {
                Debug.LogError("Aaris vehicles: authored offline candidates/catalog are missing.");
                return false;
            }
            AarisVehiclePointsFile file;
            AarisVehicleTypesFile definitions;
            try
            {
                file = AarisVehiclePointManifest.ReadPoints(points);
                if (preload?.definitions != null) definitions = preload.definitions;
                else definitions = JsonUtility.FromJson<AarisVehicleTypesFile>(catalog.text);
            }
            catch (Exception e)
            {
                Debug.LogError("Aaris vehicles: malformed offline data: " + e.Message);
                return false;
            }
            if (file == null || file.schema != 1 || file.sizeMetres != 2000 ||
                file.hubCount != 45 || file.candidates == null ||
                file.candidates.Length < 70 || definitions == null ||
                definitions.vehicles == null || definitions.vehicles.Length < 3)
            {
                Debug.LogError("Aaris vehicles: source data does not match the 2km authored world.");
                return false;
            }
            vehicleTypes = definitions.vehicles;
            prefabs = new GameObject[vehicleTypes.Length];
            remainingWeights = new int[vehicleTypes.Length];
            remainingPicks = 0;
            wheelPrefabs = new GameObject[vehicleTypes.Length];
            safeBodyPrefabs = new GameObject[vehicleTypes.Length];
            safeWheelPrefabs = new GameObject[vehicleTypes.Length];
            authoredBodyRequests = new ResourceRequest[vehicleTypes.Length];
            authoredBodyMaterialPrewarms = new Coroutine[vehicleTypes.Length];
#if UNITY_ANDROID && !UNITY_EDITOR
            stagedBodies = new StagedBody[vehicleTypes.Length];
            authoredWheelRequests = new ResourceRequest[vehicleTypes.Length];
            authoredBodiesAwaitingWheels = new GameObject[vehicleTypes.Length];
#endif
            bodyImportStages = new BodyImportStage[vehicleTypes.Length];
            authoredBodyResolved = new bool[vehicleTypes.Length];
            int availableWeight = 0;
            for (int i = 0; i < vehicleTypes.Length; i++)
            {
                var item = vehicleTypes[i];
                if (item == null || item.weight <= 0 || item.maxSpeedMetres < 8f ||
                    item.maxSpeedMetres > 28f) continue;
                if (preload != null)
                {
                    if (string.IsNullOrEmpty(item.modelResource) || string.IsNullOrEmpty(item.wheelResource))
                        continue;
                    preload.models.TryGetValue(item.modelResource, out prefabs[i]);
                    preload.models.TryGetValue(item.wheelResource, out wheelPrefabs[i]);
                }
                else
                {
                    prefabs[i] = Resources.Load<GameObject>(item.modelResource);
                    wheelPrefabs[i] = Resources.Load<GameObject>(item.wheelResource);
                }
                // Do not load multi-megabyte authored FBXs here. The small
                // legacy body/wheel pair proves the type is spawnable and stays
                // as a fail-safe; authoredBodyResolved is completed by the
                // proximity prewarmer before the first visible spawn.
                authoredBodyResolved[i] =
                    string.IsNullOrEmpty(item.authoredModelResource);
                // A valid GameObject without a usable mesh is not a drivable
                // 3D model. Remove both references so weighted selection
                // cannot plan an invisible car for an entire map sector.
                if (prefabs[i] == null || wheelPrefabs[i] == null ||
                    prefabs[i].GetComponentInChildren<Renderer>(true) == null ||
                    wheelPrefabs[i].GetComponentInChildren<Renderer>(true) == null)
                {
                    prefabs[i] = null;
                    wheelPrefabs[i] = null;
                    continue;
                }

                // A Standard/pink/missing material must never silently ship as
                // a realistic car. Fail this *type* closed, not the full match.
                if (item.preserveAuthoredUrpMaterials &&
                    (!HasCompatibleUrpMaterials(prefabs[i]) ||
                     !HasCompatibleUrpMaterials(wheelPrefabs[i])))
                {
                    Debug.LogWarning("Aaris vehicles: incompatible URP materials on " + item.id);
                    prefabs[i] = null;
                    wheelPrefabs[i] = null;
                    continue;
                }
                safeBodyPrefabs[i] = prefabs[i];
                safeWheelPrefabs[i] = wheelPrefabs[i];
                availableWeight += item.weight;
                validModels++;
            }
            // A single missing imported FBX must not disable every valid
            // vehicle on a low-memory Android device. We still refuse to
            // spawn white primitive placeholders or cars without real wheels.
            if (validModels == 0 || availableWeight <= 0)
            {
                Debug.LogError("Aaris vehicles: no usable local CC0 car and wheel models.");
                return false;
            }
            if (validModels < vehicleTypes.Length)
                Debug.LogWarning("Aaris vehicles: " + validModels + "/" +
                    vehicleTypes.Length + " local vehicle types available.");
            Texture2D palette;
            if (preload != null) palette = preload.palette;
            else palette = Resources.Load<Texture2D>("AarisVehicles/Models/colormap");
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null || palette == null)
            {
                Debug.LogError("Aaris vehicles: verified URP palette/shader missing, refusing white or pink placeholder cars.");
                return false;
            }
            // Legacy Kenney bodies and wheels share the same UV atlas but
            // should not share the same BRDF. Painted sheet metal benefits
            // from tighter reflections; tyres/rims must stay visibly rough.
            // These are two shared materials for the whole match, not per-car
            // instances, so the visual upgrade does not scale allocations with
            // the streamed vehicle count.
            paletteMaterial = new Material(shader) { name = "Aaris CC0 Kenney Car Body" };
            paletteMaterial.SetTexture("_BaseMap", palette);
            paletteMaterial.SetColor("_BaseColor", Color.white);
            // Palette mixes body, windows and trim; do NOT clear-coat the
            // atlas. Better polished response comes from restrained URP Lit
            // metallic/smoothness, with zero extra texture reads or passes.
            paletteMaterial.SetFloat("_Metallic", .24f);
            paletteMaterial.SetFloat("_Smoothness", .60f);
            paletteMaterial.enableInstancing = true;

            wheelPaletteMaterial = new Material(shader) { name = "Aaris CC0 Kenney Wheel Rubber" };
            wheelPaletteMaterial.SetTexture("_BaseMap", palette);
            wheelPaletteMaterial.SetColor("_BaseColor", Color.white);
            wheelPaletteMaterial.SetFloat("_Metallic", 0f);
            wheelPaletteMaterial.SetFloat("_Smoothness", .18f);
            wheelPaletteMaterial.enableInstancing = true;

            headlampGlassMaterial = CreateLampMaterial(shader, "Headlamp Glass",
                new Color(.53f, .63f, .70f), Color.black);
            // Bounded emitters retain lens shading in LDR without bloom.
            headlampOnMaterial = CreateLampMaterial(shader, "Active Headlights",
                new Color(.62f, .70f, .78f), new Color(.52f, .58f, .66f));
            taillampGlassMaterial = CreateLampMaterial(shader, "Rear Red Lenses",
                new Color(.42f, .028f, .024f), Color.black);
            brakeLampMaterial = CreateLampMaterial(shader, "Active Brake Lamps",
                new Color(.48f, .025f, .032f), new Color(.65f, .02f, .012f));
            reverseLampMaterial = CreateLampMaterial(shader, "Reverse Lamps",
                new Color(.62f, .70f, .78f), new Color(.60f, .68f, .76f));
            sharedLampLensMesh = BuildLampLensMesh();
            lampBezelMaterial = CreateLampMaterial(shader, "Lamp Dark Bezels",
                new Color(.035f, .045f, .052f), Color.black);
            skidMarkMaterial = CreateSkidMarkMaterial(shader);
            // Optional visual feature: absent particle shader must NEVER
            // abort otherwise valid drivable cars or cause pink materials.
            Shader smokeShader = AarisShaderCache.Find("Universal Render Pipeline/Particles/Unlit");
            if (smokeShader != null)
                exhaustMaterial = CreateExhaustMaterial(smokeShader);

            // Stable per-match plan. A multiplayer server can later provide
            // this seed to clients; local standalone has no server authority.
            randomState = unchecked((uint)DateTime.UtcNow.Ticks) ^
                unchecked((uint)Environment.TickCount) ^ 0xB4217C35u;
            if (randomState == 0) randomState = 0x89A51C3Bu;
            var candidates = new List<AarisVehiclePoint>();
            foreach (var point in file.candidates)
            {
                if (point == null || Mathf.Abs(point.x) > 950f ||
                    Mathf.Abs(point.z) > 950f) continue;
                candidates.Add(point);
            }
            Shuffle(candidates);
            var sectors = new HashSet<int>();
            // Stage one: avoid the city-first distribution by choosing one
            // candidate in every available 500x500m sector.
            foreach (var point in candidates)
            {
                int sector = Mathf.Clamp(Mathf.FloorToInt((point.x + 1000f) / 500f), 0, 3)
                    + 4 * Mathf.Clamp(Mathf.FloorToInt((point.z + 1000f) / 500f), 0, 3);
                if (sectors.Contains(sector)) continue;
                if (AddPlan(point, 100f)) sectors.Add(sector);
            }
            // Reserve the garages first, then give uncovered road stretches
            // priority over two adjoining shoulders. Use the parking bays,
            // including their offsets, for all three separation tests.
            foreach (var point in candidates)
            {
                if (plans.Count >= TargetVehicles) break;
                if (point.kind == "hub") AddPlan(point, 105f);
            }
            foreach (var point in candidates)
            {
                if (plans.Count >= TargetVehicles) break;
                if (point.kind == "roadside") AddPlan(point, LoadRadius * 1.5f);
            }
            // Fill the remaining slots in the original shuffled order.
            foreach (var point in candidates)
            {
                if (plans.Count >= TargetVehicles) break;
                AddPlan(point, 105f);
            }
            Debug.Log("AARIS_VEHICLE_MATCH planned=" + plans.Count +
                " hubs=45 authoredCandidates=" + file.candidates.Length +
                " sectorCoverage=" + sectors.Count + " (physics validated when nearby)");
            return plans.Count >= 18;
        }

        // Eight-sided flush lenses have chamfered corners rather than the
        // original full-size collision-capable primitive cubes. Six triangles
        // per lens, one shared native mesh for every streamed vehicle.
        private static Mesh BuildLampLensMesh()
        {
            var lens = new Mesh { name = "Aaris Shared Chamfered Vehicle Lens" };
            lens.vertices = new[]
            {
                new Vector3(-.46f, -.50f, 0f),
                new Vector3( .40f, -.50f, 0f),
                new Vector3( .50f, -.34f, 0f),
                new Vector3( .50f,  .31f, 0f),
                new Vector3( .40f,  .50f, 0f),
                new Vector3(-.43f,  .50f, 0f),
                new Vector3(-.50f,  .32f, 0f),
                new Vector3(-.50f, -.35f, 0f)
            };
            lens.triangles = new[]
            {
                0, 1, 2, 0, 2, 3, 0, 3, 4,
                0, 4, 5, 0, 5, 6, 0, 6, 7
            };
            lens.RecalculateNormals();
            lens.RecalculateBounds();
            return lens;
        }

        // URP Lit is already validated at scene startup. Keeping the emission
        // keyword on these shared materials avoids unique per-car GPU copies.
        private static Material CreateLampMaterial(Shader shader, string label,
            Color baseColour, Color emission)
        {
            // Reuse the bounded analytic sky/horizon response for crystal
            // lenses instead of a flat Lit sticker. This remains one opaque
            // pass and adds no texture fetch, probe or transparent overdraw.
            Shader lensShader = AarisShaderCache.Find("Aaris/Mobile Subject Lit");
            if (lensShader != null && lensShader.isSupported) shader = lensShader;
            var lamp = new Material(shader)
            {
                name = "Aaris Vehicle " + label,
                enableInstancing = true
            };
            lamp.SetColor("_BaseColor", baseColour);
            lamp.SetFloat("_Metallic", .05f);
            lamp.SetFloat("_Smoothness", .86f);
            if (lamp.HasProperty("_ClearCoatMask"))
            {
                lamp.SetFloat("_ClearCoatMask", .22f);
                lamp.SetFloat("_ClearCoatSmoothness", .88f);
            }
            lamp.SetColor("_EmissionColor", emission);
            lamp.EnableKeyword("_EMISSION");
            return lamp;
        }

        private void AttachBrakeCalipers(AarisVehicleMotor motor)
        {
            EnsureBrakeCaliperResources();
            motor.ConfigureBrakeCalipers(sharedBrakeCaliperMesh, sharedBrakeCaliperMaterial);
        }

        private void EnsureBrakeCaliperResources()
        {
            if (sharedBrakeCaliperMesh == null)
            {
                // Chamfered cast housing in metres. X is the axle,
                // Y is radial and Z follows the disc circumference.
                Vector2[] outline =
                {
                    new Vector2(-.039f, -.074f), new Vector2(-.015f, -.094f),
                    new Vector2(.030f, -.089f), new Vector2(.048f, -.060f),
                    new Vector2(.046f, .050f), new Vector2(.015f, .086f),
                    new Vector2(-.026f, .081f), new Vector2(-.042f, .050f)
                };
                float[] depth = { -.021f, -.014f, .013f, .021f };
                int count = outline.Length;
                int sideVertices = count * depth.Length;
                var vertices = new Vector3[sideVertices + count * 2];
                var indices = new List<int>(180);
                for (int ring = 0; ring < depth.Length; ring++)
                {
                    float scale = ring == 0 || ring == depth.Length - 1 ? .81f : 1f;
                    for (int i = 0; i < count; i++)
                    {
                        int at = ring * count + i;
                        vertices[at] = new Vector3(depth[ring], outline[i].x * scale, outline[i].y * scale);
                        if (ring == 0) continue;
                        int next = ring * count + (i + 1) % count;
                        indices.Add(at - count); indices.Add(next - count); indices.Add(at);
                        indices.Add(next - count); indices.Add(next); indices.Add(at);
                    }
                }
                // Split the mounting faces from the bevels so each machined
                // face reads flat at grazing angles. Triangle count is unchanged.
                int innerFace = sideVertices;
                int outerFace = innerFace + count;
                Array.Copy(vertices, 0, vertices, innerFace, count);
                Array.Copy(vertices, sideVertices - count, vertices, outerFace, count);
                for (int i = 1; i + 1 < count; i++)
                {
                    indices.Add(innerFace); indices.Add(innerFace + i + 1); indices.Add(innerFace + i);
                    indices.Add(outerFace); indices.Add(outerFace + i); indices.Add(outerFace + i + 1);
                }
                sharedBrakeCaliperMesh = new Mesh { name = "Aaris shared cast brake housing" };
                sharedBrakeCaliperMesh.vertices = vertices;
                sharedBrakeCaliperMesh.SetTriangles(indices, 0);
                sharedBrakeCaliperMesh.RecalculateNormals();
                sharedBrakeCaliperMesh.UploadMeshData(true);

                sharedBrakeCaliperMaterial = new Material(lampBezelMaterial)
                {
                    name = "Aaris shared cast brake metal",
                    enableInstancing = true
                };
                sharedBrakeCaliperMaterial.SetColor("_BaseColor", new Color(.34f, .088f, .052f));
                sharedBrakeCaliperMaterial.SetFloat("_Metallic", .34f);
                sharedBrakeCaliperMaterial.SetFloat("_Smoothness", .42f);
                if (sharedBrakeCaliperMaterial.HasProperty("_ClearCoatMask"))
                    sharedBrakeCaliperMaterial.SetFloat("_ClearCoatMask", 0f);
            }
        }

        // Skid traces live for only a couple of seconds. URP transparent
        // rendering produces thin road-bound strokes, not thick black ribbons.
        // The shared material exists once per scene, never per skid/frame.
        private static Material CreateSkidMarkMaterial(Shader shader)
        {
            var material = new Material(shader)
            {
                name = "Aaris Shared Skid Traces",
                enableInstancing = true
            };
            material.SetColor("_BaseColor",
                new Color(.075f, .073f, .070f, .62f));
            material.SetFloat("_Metallic", 0f);
            material.SetFloat("_Smoothness", .12f);
            material.SetOverrideTag("RenderType", "Transparent");
            if (material.HasProperty("_Surface"))
                material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_SrcBlend"))
                material.SetFloat("_SrcBlend",
                    (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend"))
                material.SetFloat("_DstBlend",
                    (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite"))
                material.SetFloat("_ZWrite", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue =
                (int)UnityEngine.Rendering.RenderQueue.Transparent;
            return material;
        }

        private static Material CreateExhaustMaterial(Shader shader)
        {
            var material = new Material(shader)
            {
                name = "Aaris Shared Engine Exhaust",
                enableInstancing = true
            };
            material.SetColor("_BaseColor",
                new Color(.60f, .62f, .64f, .44f));
            if (material.HasProperty("_Surface"))
                material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_SrcBlend"))
                material.SetFloat("_SrcBlend",
                    (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend"))
                material.SetFloat("_DstBlend",
                    (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite"))
                material.SetFloat("_ZWrite", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.SetOverrideTag("RenderType", "Transparent");
            material.renderQueue =
                (int)UnityEngine.Rendering.RenderQueue.Transparent;
            return material;
        }

        // The fifth tyre on some SUVs is a tailgate spare, not the bumper.
        // Whole-model bounds can therefore place rear lamps in midair,
        // behind that spare tyre. Use only the named authored body mesh when
        // its bounds are credible; fall back to the fitted full-car shell.
        // Measured once per spawn, never during driving/stream polling.
        private static bool TryGetAuthoredLampBodyBounds(Transform chassis,
            Transform visual, Bounds wholeCar, out Bounds bodyOnly)
        {
            bodyOnly = new Bounds();
            if (chassis == null || visual == null) return false;
            // The model may contain dozens of meshes/LOD helpers. A single
            // caller-owned list also serves the exact wheel-name scans.
            List<Transform> all = namedWheelQueryScratch;
            if (all == null)
                namedWheelQueryScratch = all = new List<Transform>(64);
            try
            {
                all.Clear();
                visual.GetComponentsInChildren<Transform>(true, all);
                foreach (var child in all)
                {
                    if (child == null ||
                        !child.name.EndsWith("_body",
                            StringComparison.OrdinalIgnoreCase) ||
                        child.GetComponent<MeshFilter>() == null) continue;
                    if (!TryGetVisualBoundsLocal(chassis, child, out Bounds candidate))
                        continue;
                    if (candidate.size.x < wholeCar.size.x * .55f ||
                        candidate.size.z < wholeCar.size.z * .68f ||
                        candidate.size.z > wholeCar.size.z * 1.04f ||
                        candidate.size.y < .25f)
                        continue;
                    bodyOnly = candidate;
                    return true;
                }
                return false;
            }
            finally
            {
                // A retired/failed imported car must not be retained by the
                // long-lived shared scratch buffer, even on early success.
                all.Clear();
            }
        }

        // Resolve the four first-match authored wheel names in ONE hierarchy
        // traversal. Build passes this value through facing, road alignment
        // and physical attachment; standalone callers resolve their own body.
        // The reused list releases every child reference before returning.
        [ThreadStatic] private static List<Transform> namedWheelQueryScratch;

        internal static AarisResolvedVehicleWheels ResolveEmbeddedWheels(Transform root)
        {
            if (root == null) return default;
            List<Transform> all = namedWheelQueryScratch;
            if (all == null)
                namedWheelQueryScratch = all = new List<Transform>(64);
            try
            {
                all.Clear();
                root.GetComponentsInChildren<Transform>(true, all);
                Transform fl = null, fr = null, rl = null, rr = null;
                for (int i = 0; i < all.Count; i++)
                {
                    Transform candidate = all[i];
                    if (candidate == null) continue;
                    string label = candidate.name;
                    if (fl == null && label.IndexOf("wheel_fl", StringComparison.OrdinalIgnoreCase) >= 0) fl = candidate;
                    if (fr == null && label.IndexOf("wheel_fr", StringComparison.OrdinalIgnoreCase) >= 0) fr = candidate;
                    if (rl == null && label.IndexOf("wheel_rl", StringComparison.OrdinalIgnoreCase) >= 0) rl = candidate;
                    if (rr == null && label.IndexOf("wheel_rr", StringComparison.OrdinalIgnoreCase) >= 0) rr = candidate;
                    if (fl != null && fr != null && rl != null && rr != null) break;
                }
                return new AarisResolvedVehicleWheels(root, fl, fr, rl, rr);
            }
            finally
            {
                // Never retain a streamed-out FBX hierarchy after the lookup,
                // including early matches and unexpected native query errors.
                all.Clear();
            }
        }

        // Validate only imported high-fidelity art. The legacy fallback
        // cars have their own verified proportions and should never be
        // rejected by this optional visual-quality envelope.
        internal static bool HasPlausibleAuthoredSilhouette(
            Vector3 size, float targetWidth, float targetLength)
        {
            if (float.IsNaN(size.sqrMagnitude) ||
                float.IsInfinity(size.sqrMagnitude) ||
                targetWidth <= 0f || targetLength <= 0f) return false;
            // Height limits admit the low GT coupe and tall utility/van.
            // A substantial fraction of each class's 7/8m-road footprint
            // must be visible, not squeezed into a toy-sized body.
            return size.x >= targetWidth * .74f &&
                size.x <= targetWidth * 1.08f &&
                size.z >= targetLength * .78f &&
                size.z <= targetLength * 1.08f &&
                size.y >= .82f && size.y <= 2.58f &&
                size.x >= size.z * .28f &&
                size.x <= size.z * .72f;
        }

        // FBX exporters disagree about forward axes. The higher-fidelity
        // vehicles have semantic wheel names, so infer their true nose from
        // front-vs-rear axle centers after the broad X/Z bounds correction.
        // This is one spawn-time hierarchy pass and never touches physics.
        private static void FaceEmbeddedVehicleForward(Transform chassis,
            Transform model, AarisResolvedVehicleWheels wheels)
        {
            if (chassis == null || model == null || !wheels.IsFor(model)) return;
            Transform fl = wheels.FrontLeft;
            Transform fr = wheels.FrontRight;
            Transform rl = wheels.RearLeft;
            Transform rr = wheels.RearRight;
            if (fl == null || fr == null || rl == null || rr == null) return;
            float frontZ = (chassis.InverseTransformPoint(fl.position).z +
                            chassis.InverseTransformPoint(fr.position).z) * .5f;
            float rearZ = (chassis.InverseTransformPoint(rl.position).z +
                           chassis.InverseTransformPoint(rr.position).z) * .5f;
            if (Mathf.Abs(frontZ - rearZ) < .20f) return;
            if (frontZ < rearZ)
                model.localRotation *= Quaternion.Euler(0f, 180f, 0f);
        }

        // Imported bodies are authored around different origins. Once the
        // whole model is uniformly scaled, align the actual FOUR tyre bottoms
        // to a common world-ground reference at the authored road support.
        // Static prefab/spawn-time only: no raycasts, frame allocations or
        // runtime correction of vehicle Rigidbody velocity.
        private static bool AlignEmbeddedTyresToRoad(Transform chassis,
            Transform model, AarisResolvedVehicleWheels wheels)
        {
            if (chassis == null || model == null || !wheels.IsFor(model)) return false;
            float totalBottom = 0f;
            float minimumBottom = float.PositiveInfinity;
            float maximumBottom = float.NegativeInfinity;
            for (int i = 0; i < 4; i++)
            {
                Transform tyre = wheels[i];
                if (tyre == null || !TryGetVisualBoundsLocal(
                    chassis, tyre, out Bounds tyreBounds)) return false;
                float diameter = Mathf.Max(tyreBounds.size.y, tyreBounds.size.z);
                if (diameter < .40f || diameter > 1.06f) return false;
                float bottom = tyreBounds.min.y;
                if (float.IsNaN(bottom) || float.IsInfinity(bottom)) return false;
                totalBottom += bottom;
                minimumBottom = Mathf.Min(minimumBottom, bottom);
                maximumBottom = Mathf.Max(maximumBottom, bottom);
            }
            // Different wheel heights indicate a tilted/broken source rig,
            // not a value to correct by blindly moving the whole car.
            if (maximumBottom - minimumBottom > .22f) return false;
            // Spawn support raises the chassis root .71 m above the ground.
            // The tyres should start with a slight 10 cm spring-compression
            // margin, not float 60+ cm above roads before PhysX settles.
            const float TyreBottomInChassis = -.71f + .10f;
            float offset = TyreBottomInChassis - totalBottom * .25f;
            if (Mathf.Abs(offset) > .95f) return false;
            model.localPosition += Vector3.up * offset;
            return true;
        }

        private static bool HasEmbeddedWheelSet(GameObject source)
        {
            if (source == null) return false;
            bool fl = false, fr = false, rl = false, rr = false;
            List<Transform> all = namedWheelQueryScratch;
            if (all == null)
                namedWheelQueryScratch = all = new List<Transform>(64);
            try
            {
                all.Clear();
                source.GetComponentsInChildren<Transform>(true, all);
                foreach (var t in all)
                {
                    if (t == null) continue;
                    // The original wheel tokens are ASCII: compare names in
                    // place instead of allocating one lowercased copy per node.
                    string label = t.name;
                    fl |= label.IndexOf("wheel_fl",
                        StringComparison.OrdinalIgnoreCase) >= 0;
                    fr |= label.IndexOf("wheel_fr",
                        StringComparison.OrdinalIgnoreCase) >= 0;
                    rl |= label.IndexOf("wheel_rl",
                        StringComparison.OrdinalIgnoreCase) >= 0;
                    rr |= label.IndexOf("wheel_rr",
                        StringComparison.OrdinalIgnoreCase) >= 0;
                    if (fl && fr && rl && rr) return true;
                }
                return false;
            }
            finally
            {
                all.Clear();
            }
        }


        internal static bool UsesAutomotivePaint(Material material)
        {
            if (material == null || !material.HasProperty("_AarisPaintColor") ||
                !material.IsKeywordEnabled("_AARIS_AUTOMOTIVE_FINISH")) return false;
            Shader shader = material.shader;
            return shader != null && (shader == AarisShaderCache.Find("Aaris/Mobile Automotive Lit") ||
                shader.name == "Aaris/Mobile Automotive Lit");
        }

        private static bool TryGetAuthoredPaintMask(Material source,
            out float mode, out float referenceLuma)
        {
            mode = 0f; referenceLuma = 1f;
            string label = source.name.ToLowerInvariant();
            if (label.Contains("aarispaint")) return true;
            // Exact verified body atlases only. G is linear paint coverage;
            // original metallic R, unused B and smoothness A stay unchanged.
            if (label.Contains("1990s-hatchback_body_pbr")) referenceLuma = .40400490f;
            else if (label.Contains("1990s-suv_body_pbr")) referenceLuma = .47602960f;
            else if (label.Contains("1990s-pickup-truck_body_pbr")) referenceLuma = .51550294f;
            else return false;
            mode = 2f;
            return source.HasProperty("_MetallicGlossMap") &&
                source.GetTexture("_MetallicGlossMap") != null &&
                source.IsKeywordEnabled("_METALLICSPECGLOSSMAP");
        }

        private static bool ConfigureAutomotivePaint(Material material,
            float maskMode, float referenceLuma)
        {
            Shader shader = AarisShaderCache.Find("Aaris/Mobile Automotive Lit");
            if (shader == null || !shader.isSupported) return false;
            string[] keywords = material.shaderKeywords;
            material.shader = shader;
            material.shaderKeywords = keywords;
            material.DisableKeyword("_CLEARCOAT");
            material.DisableKeyword("_CLEARCOATMAP");
            material.DisableKeyword("_SPECULAR_SETUP");
            material.SetFloat("_WorkflowMode", 1f);
            material.EnableKeyword("_AARIS_AUTOMOTIVE_FINISH");
            material.SetFloat("_AarisAutomotiveFinish", 1f);
            material.SetFloat("_AarisPaintMaskMode", maskMode);
            material.SetFloat("_AarisPaintReferenceLuma", referenceLuma);
            material.SetColor("_AarisPaintColor", Color.white);
            material.SetFloat("_AarisPaintMetallic", .26f);
            material.SetFloat("_AarisPaintSmoothness", .68f);
            material.SetFloat("_AarisReflectionStrength", .65f);
            material.SetFloat("_AarisSpecularAA", .25f);
            material.SetFloat("_ClearCoatMask", .42f);
            material.SetFloat("_ClearCoatSmoothness", .84f);
            return true;
        }

        private static void ConfigureOpaqueVehicleGlass(Material material)
        {
            UseSubjectReflections(material);
            material.SetColor("_BaseColor", new Color(.026f, .060f, .085f, 1f));
            material.SetFloat("_Metallic", .02f);
            material.SetFloat("_Smoothness", .82f);
            // The Subject Lit shader reads these scalars for its bounded
            // analytic top layer even though the heavyweight URP clear-coat
            // variant remains disabled. This gives opaque glass a cool sky,
            // pale horizon and dark cabin separation in the same pass.
            material.SetFloat("_ClearCoatMask", .72f);
            material.SetFloat("_ClearCoatSmoothness", .94f);
            material.SetFloat("_Surface", 0f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
            material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.Zero);
            material.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.Zero);
            material.SetFloat("_ZWrite", 1f);
            material.SetFloat("_AlphaClip", 0f);
            material.SetFloat("_AlphaToMask", 0f);
            material.SetOverrideTag("RenderType", "Opaque");
            material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            material.DisableKeyword("_ALPHAMODULATE_ON");
            material.DisableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_CLEARCOAT");
            material.DisableKeyword("_CLEARCOATMAP");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
        }

        private static bool SameWheelMaterialSource(Material a, Material b)
        {
            if (a == null || b == null || a.shader != b.shader ||
                a.renderQueue != b.renderQueue || a.enableInstancing != b.enableInstancing ||
                a.doubleSidedGI != b.doubleSidedGI || a.globalIlluminationFlags != b.globalIlluminationFlags)
                return false;
            string[] keys = a.shaderKeywords;
            if (keys.Length != b.shaderKeywords.Length) return false;
            foreach (string key in keys) if (!b.IsKeywordEnabled(key)) return false;
            // Restricted to authored wheel sources; compare all shader values,
            // including future maps and their UV transforms, before sharing.
            Shader shader = a.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                int property = shader.GetPropertyNameId(i);
                switch (shader.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        if (!a.GetColor(property).Equals(b.GetColor(property))) return false;
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        if (!a.GetVector(property).Equals(b.GetVector(property))) return false;
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        if (a.GetTexture(property) != b.GetTexture(property) ||
                            !a.GetTextureOffset(property).Equals(b.GetTextureOffset(property)) ||
                            !a.GetTextureScale(property).Equals(b.GetTextureScale(property))) return false;
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Int:
                        if (a.GetInteger(property) != b.GetInteger(property)) return false;
                        break;
                    default:
                        if (!a.GetFloat(property).Equals(b.GetFloat(property))) return false;
                        break;
                }
            }
            if (a.GetTag("RenderType", false) != b.GetTag("RenderType", false) ||
                a.GetTag("Queue", false) != b.GetTag("Queue", false) ||
                a.GetTag("DisableBatching", false) != b.GetTag("DisableBatching", false) ||
                a.GetTag("ForceNoShadowCasting", false) != b.GetTag("ForceNoShadowCasting", false))
                return false;
            for (int i = 0; i < a.passCount; i++)
            {
                string pass = a.GetPassName(i);
                if (a.GetShaderPassEnabled(pass) != b.GetShaderPassEnabled(pass)) return false;
            }
            return true;
        }

        private Material AuthoredUrpMaterial(Material source)
        {
            if (source == null) return paletteMaterial;
            if (authoredMaterialCache.TryGetValue(source, out Material cached) &&
                cached != null) return cached;
            if (originalMaterials.Contains(source)) return source;
            Material converted = ConvertAuthoredSource(source);
            if (converted == source) originalMaterials.Add(source);
            return converted;
        }

        private Material ConvertAuthoredSource(Material source)
        {
            if (source.shader != null && source.shader.name == "Aaris/Mobile Automotive Lit") return source;
            // Most vendor FBXs already import valid URP Lit PBR textures.
            // Their separate paint/glazing material slots can be polished,
            // but never change an asset or clear-coat a mixed tyre/paint
            // atlas. One source material gets at most one scene-owned copy.
            if (source.shader != null && source.shader.name == "Universal Render Pipeline/Lit")
            {
                string sourceLabel = source.name.ToLowerInvariant();
                bool paint = TryGetAuthoredPaintMask(source, out float maskMode, out float referenceLuma);
                bool separateGlass = sourceLabel.Contains("glass") || sourceLabel.Contains("window");
                bool tyre = sourceLabel.Contains("_tire_x") || sourceLabel.Contains("_tyre_x") ||
                    sourceLabel.Contains("aarisrubber") || sourceLabel.Contains("aaristire") ||
                    sourceLabel == "aarisroadgt_tyre";
                bool steelRotor = sourceLabel.Contains("_hubcap_x");
                bool rim = sourceLabel.Contains("_rim_x") || steelRotor ||
                    sourceLabel.Contains("aarismetal") || sourceLabel.Contains("alloy") || sourceLabel.Contains("chrome");
                bool trim = sourceLabel.Contains("_trim_charcoal_x") || sourceLabel.Contains("_rubber_trim_x") ||
                    sourceLabel.Contains("aarisdark");
                if (!paint && !separateGlass && !tyre && !rim && !trim) return source;
                bool vendorWheel = sourceLabel.Contains("_tire_x") || sourceLabel.Contains("_tyre_x") ||
                    sourceLabel.Contains("_rim_x") || sourceLabel.Contains("_hubcap_x") ||
                    sourceLabel.Contains("_trim_charcoal_x");
                int wheelKind = tyre ? 0 : steelRotor ? 3 : rim ? 1 : trim ? 2 : -1;
                if (vendorWheel && wheelKind >= 0)
                    for (int i = 0; i < sharedWheelSources.Count; i++)
                        if (sharedWheelKinds[i] == wheelKind && sharedWheelMaterials[i] != null &&
                            SameWheelMaterialSource(source, sharedWheelSources[i]))
                        {
                            authoredMaterialCache[source] = sharedWheelMaterials[i];
                            return sharedWheelMaterials[i];
                        }
                var polished = new Material(source) { name = "Aaris Automotive " + source.name, enableInstancing = true };
                if (paint && (!source.HasProperty("_Surface") || source.GetFloat("_Surface") < .5f))
                    ConfigureAutomotivePaint(polished, maskMode, referenceLuma);
                else if (separateGlass)
                    ConfigureOpaqueVehicleGlass(polished);
                else if (tyre || trim)
                {
                    // Explicit rubber/trim slots: keep authored texture and normal detail.
                    Color original = source.GetColor("_BaseColor");
                    float scale = tyre ? .68f : .62f;
                    polished.SetColor("_BaseColor", new Color(original.r * scale,
                        original.g * scale, original.b * scale, original.a));
                    polished.SetFloat("_Metallic", 0f);
                    polished.SetFloat("_Smoothness", tyre ? .14f : .28f);
                    if (tyre && source.IsKeywordEnabled("_NORMALMAP"))
                        polished.SetFloat("_BumpScale", 1.20f);
                }
                else if (rim)
                {
                    UseSubjectReflections(polished);
                    // The existing hubcap slot carries recessed brake steel;
                    // keep it distinct from the brighter outer alloy and lugs.
                    polished.SetColor("_BaseColor", steelRotor
                        ? new Color(.18f, .19f, .205f, 1f) : new Color(.32f, .33f, .345f, 1f));
                    polished.SetFloat("_Metallic", steelRotor ? .75f : .82f);
                    polished.SetFloat("_Smoothness", steelRotor ? .38f : .41f);
                }
                authoredMaterialCache[source] = polished;
                if (vendorWheel && wheelKind >= 0)
                {
                    sharedWheelSources.Add(source);
                    sharedWheelMaterials.Add(polished);
                    sharedWheelKinds.Add(wheelKind);
                }
                return polished;
            }
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) return paletteMaterial;
            var result = new Material(shader)
            {
                name = "Aaris Authored URP " + source.name,
                enableInstancing = true
            };
            Color baseColor = Color.white;
            if (source.HasProperty("_BaseColor"))
                baseColor = source.GetColor("_BaseColor");
            else if (source.HasProperty("_Color"))
                baseColor = source.GetColor("_Color");
            if (result.HasProperty("_BaseColor")) result.SetColor("_BaseColor", baseColor);
            string baseProperty = source.HasProperty("_BaseMap") &&
                source.GetTexture("_BaseMap") != null ? "_BaseMap" : "_MainTex";
            AarisVehicleSurfaceMaps.Transfer(source, result, baseProperty, "_BaseMap");

            if (AarisVehicleSurfaceMaps.Transfer(source, result, "_BumpMap",
                "_BumpMap") != null)
            {
                result.EnableKeyword("_NORMALMAP");
                AarisVehicleSurfaceMaps.TransferStrength(source, result,
                    "_BumpScale", 1f, 2f);
            }
            if (AarisVehicleSurfaceMaps.Transfer(source, result, "_MetallicGlossMap",
                "_MetallicGlossMap") != null)
                result.EnableKeyword("_METALLICSPECGLOSSMAP");
            if (AarisVehicleSurfaceMaps.Transfer(source, result, "_OcclusionMap",
                "_OcclusionMap") != null)
            {
                result.EnableKeyword("_OCCLUSIONMAP");
                AarisVehicleSurfaceMaps.TransferStrength(source, result,
                    "_OcclusionStrength");
            }
            float metallic = source.HasProperty("_Metallic")
                ? source.GetFloat("_Metallic") : .12f;
            float smoothness = source.HasProperty("_Smoothness")
                ? source.GetFloat("_Smoothness") :
                source.HasProperty("_Glossiness")
                    ? source.GetFloat("_Glossiness") : .38f;
            if (result.HasProperty("_Metallic"))
                result.SetFloat("_Metallic", Mathf.Clamp01(metallic));
            if (result.HasProperty("_Smoothness"))
                result.SetFloat("_Smoothness", Mathf.Clamp01(smoothness));

            string label = source.name.ToLowerInvariant();
            bool glass = label.Contains("glass") || label.Contains("window");
            bool darkTrim = label.Contains("dark") || label.Contains("black") ||
                label.Contains("grey") || label.Contains("tire") ||
                label.Contains("tyre") || label.Contains("rubber") ||
                label.Contains("seat") || label.Contains("interior");
            bool bareMetal = label.Contains("aarismetal") ||
                label.Contains("chrome") || label.Contains("alloy");
            bool headlight = label.Contains("headlight");
            bool taillight = label.Contains("taillight") ||
                label.Contains("tail_light");
            if (glass)
            {
                UseSubjectReflections(result);
                // Legacy imported OBJ glass lacks a modelled cabin. Drawing
                // its panes semi-transparent adds sorting/overdraw on 2GB
                // phones and makes the unbuilt interior look like a hole.
                // Retain a glazed, tinted URP surface but keep it opaque.
                // Imported true PBR URP car glass uses the separate pass above.
                Color smoked = Color.Lerp(
                    new Color(.11f, .17f, .23f, 1f), baseColor, .18f);
                smoked.a = 1f;
                if (result.HasProperty("_BaseColor"))
                    result.SetColor("_BaseColor", smoked);
                if (result.HasProperty("_Metallic")) result.SetFloat("_Metallic", .05f);
                if (result.HasProperty("_Smoothness")) result.SetFloat("_Smoothness", .84f);
                if (result.HasProperty("_ClearCoatMask"))
                    result.SetFloat("_ClearCoatMask", .72f);
                if (result.HasProperty("_ClearCoatSmoothness"))
                    result.SetFloat("_ClearCoatSmoothness", .94f);
                result.SetOverrideTag("RenderType", "Opaque");
                if (result.HasProperty("_Surface")) result.SetFloat("_Surface", 0f);
                if (result.HasProperty("_SrcBlend"))
                    result.SetFloat("_SrcBlend",
                        (float)UnityEngine.Rendering.BlendMode.One);
                if (result.HasProperty("_DstBlend"))
                    result.SetFloat("_DstBlend",
                        (float)UnityEngine.Rendering.BlendMode.Zero);
                if (result.HasProperty("_ZWrite")) result.SetFloat("_ZWrite", 1f);
                result.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                result.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
            }
            else if (headlight || taillight)
            {
                if (result.HasProperty("_Metallic")) result.SetFloat("_Metallic", .04f);
                if (result.HasProperty("_Smoothness")) result.SetFloat("_Smoothness", .68f);
                if (result.HasProperty("_EmissionColor"))
                {
                    Color glow = headlight
                        ? new Color(1.1f, 1.05f, .82f, 1f)
                        : new Color(.72f, .018f, .01f, 1f);
                    result.SetColor("_EmissionColor", glow);
                    result.EnableKeyword("_EMISSION");
                }
            }
            else if (darkTrim)
            {
                if (result.HasProperty("_Metallic")) result.SetFloat("_Metallic", .06f);
                if (result.HasProperty("_Smoothness")) result.SetFloat("_Smoothness", .20f);
            }
            else if (bareMetal)
            {
                UseSubjectReflections(result);
                // Exposed alloy is a separate PBR material from matte rubber.
                if (result.HasProperty("_Metallic")) result.SetFloat("_Metallic", .66f);
                if (result.HasProperty("_Smoothness")) result.SetFloat("_Smoothness", .52f);
            }
            else
            {
                // Painted steel: enough reflection to read body curvature but
                // not the mirror-like toy finish produced by smoothness=1.
                if (result.HasProperty("_Metallic")) result.SetFloat("_Metallic", .32f);
                if (result.HasProperty("_Smoothness")) result.SetFloat("_Smoothness", .58f);
                // Clear coat only on single-purpose painted panels;
                // never on shared atlases, tyres, lamps or glass.
                if (label.Contains("aarispaint") &&
                    result.HasProperty("_ClearCoatMask"))
                {
                    result.SetFloat("_ClearCoatMask", .34f);
                    if (result.HasProperty("_ClearCoatSmoothness"))
                        result.SetFloat("_ClearCoatSmoothness", .74f);
                    result.EnableKeyword("_CLEARCOAT");
                }
            }
            if (glass) ConfigureOpaqueVehicleGlass(result);
            else if (TryGetAuthoredPaintMask(result, out float convertedMaskMode, out float convertedReferenceLuma))
                ConfigureAutomotivePaint(result, convertedMaskMode, convertedReferenceLuma);
            authoredMaterialCache[source] = result;
            return result;
        }

        // Only dedicated glass and alloy slots use this existing bounded
        // sky/horizon fill so these surfaces remain readable without a
        // scene reflection environment. Keep
        // their authored maps/keywords and the same cached material; paint
        // atlases and rubber retain their separate routes. No new pass,
        // texture lookup, transparent surface, or reflection probe.
        private static void UseSubjectReflections(Material material)
        {
            Shader shader = AarisShaderCache.Find("Aaris/Mobile Subject Lit");
            if (shader == null || !shader.isSupported) return;
            string[] keywords = material.shaderKeywords;
            material.shader = shader;
            material.shaderKeywords = keywords;
        }

        private Material glazingMaterial, cabinMaterial;
        private readonly Mesh[] cabinMeshes = new Mesh[3];

        private void FitAuthoredGlazing(GameObject body, Transform chassis, GameObject source,
            AarisVehicleType type)
        {
            const string prefix = "Aaris Automotive ";
            const string hatch = "1990s-hatchback", suv = "1990s-suv";
            const string utility = "1990s-pickup-truck", gt = "AarisRoadGT";
            const string pane = "_window_glass_x";
            int profile;
            string expectedSource, convertedWindowName;
            switch (type.id)
            {
                case "Hatchback":
                    profile = 0; expectedSource = hatch; convertedWindowName = prefix + hatch + pane; break;
                case "SUV":
                    profile = 1; expectedSource = suv; convertedWindowName = prefix + suv + pane; break;
                case "Utility":
                    profile = 2; expectedSource = utility; convertedWindowName = prefix + utility + pane; break;
                case "GT":
                    profile = -1; expectedSource = gt; convertedWindowName = prefix + gt + "_Glass"; break;
                default: return;
            }

            // Only the exact fleet sources have verified cabin openings. Legacy
            // fallback panes continue to draw opaque over their closed shells.
            if (!string.Equals(source.name, expectedSource, StringComparison.Ordinal)) return;
            Shader glass = AarisShaderCache.Find("Aaris/Mobile Vehicle Glazing");
            if (glass == null || !glass.isSupported) return;

            body.GetComponentsInChildren<Renderer>(true, buildRenderers);
            try
            {
                foreach (Renderer renderer in buildRenderers)
                {
                    if (renderer == null || !renderer.enabled || renderer.forceRenderingOff) continue;
                    renderer.GetSharedMaterials(buildMaterialSlots);
                    int i = type.FindGlazingSlot(buildMaterialSlots, convertedWindowName);
                    if (i < 0) continue;
                    if (profile >= 0)
                    {
                        // Vendor glazing is a dedicated mesh. Place the trim and
                        // seats against these fitted bounds instead of the shell AABB.
                        if (buildMaterialSlots.Count != 1 || !TryGetVisualBoundsLocal(chassis,
                            renderer.transform, out Bounds windows) ||
                            windows.size.x < .8f || windows.size.y < .20f || windows.size.z < .75f)
                            return;
                        Shader interior = AarisShaderCache.Find("Aaris/Mobile Vehicle Interior");
                        if (interior == null || !interior.isSupported) return;
                        if (cabinMaterial == null)
                            cabinMaterial = new Material(interior) { name = "Aaris Interior Trim", enableInstancing = true };
                        if (cabinMeshes[profile] == null)
                            cabinMeshes[profile] = AarisVehicleCabin.Build(profile);
                        AarisVehicleCabin.Add(body.transform, chassis, windows, cabinMeshes[profile], cabinMaterial);
                    }
                    if (glazingMaterial == null)
                        glazingMaterial = new Material(glass) { name = "Aaris Smoked Glazing", enableInstancing = true };
                    buildMaterialSlots[i] = glazingMaterial;
                    renderer.SetSharedMaterials(buildMaterialSlots);
                    return;
                }
            }
            finally { buildMaterialSlots.Clear(); buildRenderers.Clear(); }
        }

        private void ApplyAuthoredMaterials(IReadOnlyList<Renderer> renderers)
        {
            for (int r = 0; r < renderers.Count; r++)
            {
                Renderer renderer = renderers[r];
                if (renderer == null) continue;
                renderer.GetSharedMaterials(buildMaterialSlots);
                bool changed = false;
                for (int i = 0; i < buildMaterialSlots.Count; i++)
                {
                    Material original = buildMaterialSlots[i];
                    Material converted = AuthoredUrpMaterial(original);
                    if (converted == original) continue;
                    buildMaterialSlots[i] = converted;
                    changed = true;
                }
                if (changed) renderer.SetSharedMaterials(buildMaterialSlots);
            }
        }

        // One import-time check per model, never a frame-loop allocation.
        // Source FBXs need explicit URP Lit material authoring in the Editor.
        private static bool HasCompatibleUrpMaterials(GameObject source)
        {
            if (source == null) return false;
            List<Renderer> renderers = validationRenderers;
            if (renderers == null)
                validationRenderers = renderers = new List<Renderer>(12);
            List<Material> materials = validationMaterials;
            if (materials == null)
                validationMaterials = materials = new List<Material>(8);
            try
            {
                renderers.Clear();
                source.GetComponentsInChildren<Renderer>(true, renderers);
                if (renderers.Count == 0) return false;
                foreach (var renderer in renderers)
                {
                    if (renderer == null) return false;
                    materials.Clear();
                    // Unity's GetSharedMaterials(List<Material>) reads the
                    // exact original shared slots without a new Material[].
                    renderer.GetSharedMaterials(materials);
                    if (materials.Count == 0) return false;
                    foreach (var material in materials)
                    {
                        if (material == null || material.shader == null ||
                            material.shader.name != "Universal Render Pipeline/Lit" ||
                            !material.HasProperty("_BaseColor") ||
                            !material.HasProperty("_Metallic") ||
                            !material.HasProperty("_Smoothness")) return false;
                    }
                }
                return true;
            }
            finally
            {
                materials.Clear();
                renderers.Clear();
            }
        }

        private int TypeIndex(AarisVehicleType type)
        {
            if (type == null || vehicleTypes == null) return -1;
            for (int i = 0; i < vehicleTypes.Length; i++)
                if (ReferenceEquals(vehicleTypes[i], type)) return i;
            return -1;
        }

        private void CommitAuthoredBody(int i, GameObject authoredBody, GameObject loadedWheel = null)
        {
            var item = vehicleTypes[i];
            if (authoredBody == null ||
                authoredBody.GetComponentInChildren<Renderer>(true) == null)
                return;
            if (HasEmbeddedWheelSet(authoredBody))
            {
                PublishConvertedBody(i, authoredBody, true);
                return;
            }
            if (!string.IsNullOrEmpty(item.authoredWheelResource))
            {
                // The Android prewarmer integrates this separate mesh on a
                // DIFFERENT admitted frame than the authored vehicle body.
                // Editor behaviour remains unchanged for synchronous previews.
#if UNITY_ANDROID && !UNITY_EDITOR
                GameObject authoredWheel = loadedWheel;
#else
                GameObject authoredWheel =
                    Resources.Load<GameObject>(item.authoredWheelResource);
#endif
                if (HasCompatibleUrpMaterials(authoredBody) &&
                    HasCompatibleUrpMaterials(authoredWheel))
                {
                    prefabs[i] = authoredBody;
                    wheelPrefabs[i] = authoredWheel;
                    item.preserveAuthoredUrpMaterials = true;
                    item.useEmbeddedAuthoredWheels = false;
                    item.convertAuthoredBodyMaterials = false;
                }
                return;
            }
            PublishConvertedBody(i, authoredBody, false);
        }

        // The mesh and wheel layout were validated on an admitted import
        // frame. Publishing them together requires no more hierarchy reads.
        private void PublishConvertedBody(int i, GameObject authoredBody, bool embedded)
        {
            var item = vehicleTypes[i];
            if (embedded)
            {
                prefabs[i] = authoredBody;
                wheelPrefabs[i] = authoredBody;
                item.useEmbeddedAuthoredWheels = true;
                item.preserveAuthoredUrpMaterials = false;
                item.convertAuthoredBodyMaterials = false;
                return;
            }
            prefabs[i] = authoredBody;
            item.convertAuthoredBodyMaterials = true;
            item.useEmbeddedAuthoredWheels = false;
            item.preserveAuthoredUrpMaterials = false;
        }

        private bool IsPrewarmSource(int i, GameObject source)
        {
            if (source == null) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (stagedBodies[i].source == source) return true;
#endif
            return prefabs[i] == source;
        }

        // Legacy imports block placement and retain their two-second fallback.
        // Staged imports have a separately timed, drivable resident pair. At
        // the same deadline promote the next slice instead of making the next
        // spawn convert every unfinished material in a single frame.
        private static bool ClaimMaterialSlice(bool staged, double deadline)
        {
            if (staged && Time.realtimeSinceStartupAsDouble >= deadline)
                return AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.General, due: true);
            return AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild();
        }

        // Convert the immutable prefab's shared paint before the first roadside build.
        // Each admission handles at most one previously unseen material.
        private IEnumerator PrewarmBodyMaterials(int typeIndex, GameObject source)
        {
            ResourceRequest owner = authoredBodyRequests[typeIndex];
            double deadline = Time.realtimeSinceStartupAsDouble + 2.0;
            bool staged = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            staged = stagedBodies[typeIndex].source == source &&
                safeBodyPrefabs[typeIndex] != null && safeWheelPrefabs[typeIndex] != null &&
                prefabs[typeIndex] == safeBodyPrefabs[typeIndex] &&
                wheelPrefabs[typeIndex] == safeWheelPrefabs[typeIndex];
#endif
            try
            {
                yield return null;
                while (!ClaimMaterialSlice(staged, deadline))
                {
                    if (!staged && Time.realtimeSinceStartupAsDouble >= deadline) yield break;
                    yield return null;
                }
                if (!IsPrewarmSource(typeIndex, source) ||
                    Time.unscaledTime < parkedCacheAllowedAt ||
                    (!staged && Time.realtimeSinceStartupAsDouble >= deadline)) yield break;
                var renderers = source.GetComponentsInChildren<Renderer>(true);
                var slots = new List<Material>(8);
                var seen = new HashSet<Material>();
                const int MaxSlotReadsPerSlice = 4;
                int remainingSlotReads = MaxSlotReadsPerSlice;
                foreach (Renderer renderer in renderers)
                {
                    if (renderer == null) continue;
                    // Reading the slots can integrate imported textures even when all
                    // materials are already cached. Bound those reads independently.
                    if (remainingSlotReads == 0)
                    {
                        yield return null;
                        while (!ClaimMaterialSlice(staged, deadline))
                        {
                            if (!staged && Time.realtimeSinceStartupAsDouble >= deadline) yield break;
                            yield return null;
                        }
                        if (!IsPrewarmSource(typeIndex, source) || Time.unscaledTime < parkedCacheAllowedAt ||
                            (!staged && Time.realtimeSinceStartupAsDouble >= deadline))
                            yield break;
                        remainingSlotReads = MaxSlotReadsPerSlice;
                    }
                    remainingSlotReads--;
                    renderer.GetSharedMaterials(slots);
                    foreach (Material material in slots)
                    {
                        if (material == null || !seen.Add(material) ||
                            authoredMaterialCache.ContainsKey(material) ||
                            originalMaterials.Contains(material)) continue;
                        yield return null;
                        while (!ClaimMaterialSlice(staged, deadline))
                        {
                            if (!staged && Time.realtimeSinceStartupAsDouble >= deadline) yield break;
                            yield return null;
                        }
                        if (!IsPrewarmSource(typeIndex, source) || Time.unscaledTime < parkedCacheAllowedAt ||
                            (!staged && Time.realtimeSinceStartupAsDouble >= deadline))
                            yield break;
                        using (new AarisMobileStreamingFrameGate.WorkTimer(AarisMobileStreamingFrameGate.Work.General))
                            AuthoredUrpMaterial(material);
                        remainingSlotReads = 0; // start the next renderer on another frame
                    }
                }
#if UNITY_ANDROID && !UNITY_EDITOR
                // The whole fleet shares one brake mesh and material. Spend
                // one spare slot here, with no extra wait if denied. An urgent
                // arrival can still initialise them in AttachBrakeCalipers.
                if (paceVehicleTransitions && sharedBrakeCaliperMesh == null &&
                    (staged ? stagedBodies[typeIndex].embedded : vehicleTypes[typeIndex].useEmbeddedAuthoredWheels))
                {
                    yield return null;
                    if (sharedBrakeCaliperMesh == null && IsPrewarmSource(typeIndex, source) &&
                        Time.unscaledTime >= parkedCacheAllowedAt &&
                        !AarisAndroidMemoryPressure.RecentPressure &&
                        AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                    {
                        using (new AarisMobileStreamingFrameGate.WorkTimer(AarisMobileStreamingFrameGate.Work.General))
                            EnsureBrakeCaliperResources();
                    }
                }
#endif
            }
            finally
            {
                CompleteBodyMaterialPrewarm(typeIndex, owner);
            }
        }

        private void CompleteBodyMaterialPrewarm(int typeIndex, ResourceRequest owner)
        {
            // A newer load owns its own completion. Normal completion and an
            // explicit pressure/disable cancellation release only this request.
            if (owner == null || authoredBodyRequests[typeIndex] != owner) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            var staged = stagedBodies[typeIndex];
            stagedBodies[typeIndex] = default;
            if (staged.source != null)
                PublishConvertedBody(typeIndex, staged.source, staged.embedded);
#endif
            authoredBodyMaterialPrewarms[typeIndex] = null;
            authoredBodyRequests[typeIndex] = null;
            authoredBodyResolved[typeIndex] = true;
        }

        private void CancelBodyMaterialPrewarms()
        {
            if (authoredBodyMaterialPrewarms == null) return;
            for (int i = 0; i < authoredBodyMaterialPrewarms.Length; i++)
            {
                Coroutine operation = authoredBodyMaterialPrewarms[i];
                if (operation == null) continue;
                ResourceRequest owner = authoredBodyRequests[i];
                StopCoroutine(operation);
                // Unity may stop the iterator without invoking its finally.
                // A required visible car must keep the existing cold-build
                // path after pressure/disable, rather than wait for lost work.
                CompleteBodyMaterialPrewarm(i, owner);
            }
        }

        private void PumpAuthoredBodyLoads()
        {
            if (authoredBodyRequests == null) return;
            for (int i = 0; i < authoredBodyRequests.Length; i++)
            {
                // Keep the completed ResourceRequest as the existing prefetch
                // sentinel until its sliced material work has really finished.
                if (authoredBodyMaterialPrewarms[i] != null) continue;
#if UNITY_ANDROID && !UNITY_EDITOR
                // An authored sedan wheel must never synchronously import on
                // the exact frame that binds its multi-mesh body. Retain the
                // old lightweight body/wheel until both have been validated.
                if (authoredBodiesAwaitingWheels[i] != null)
                {
                    ResourceRequest wheelRequest = authoredWheelRequests[i];
                    if (wheelRequest == null)
                    {
                        authoredWheelRequests[i] =
                            AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
                                vehicleTypes[i].authoredWheelResource);
                        continue; // admission rejected or async load just began
                    }
                    if (!wheelRequest.isDone ||
                        !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                        continue;
                    CommitAuthoredBody(i, authoredBodiesAwaitingWheels[i],
                        wheelRequest.asset as GameObject);
                    authoredWheelRequests[i] = null;
                    authoredBodiesAwaitingWheels[i] = null;
                    authoredBodyRequests[i] = null;
                    authoredBodyResolved[i] = true;
                    continue;
                }
#endif
                var request = authoredBodyRequests[i];
                if (request == null || !request.isDone) continue;
                GameObject body = null;
                if (bodyImportStages[i] != BodyImportStage.WaitingForFallback)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    // The completion frame and busy frames must not inspect
                    // the asset or traverse the newly imported hierarchy.
                    if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                        continue;
#endif
                    body = request.asset as GameObject;
                }
                if (body != null &&
                    body.GetComponentInChildren<Renderer>(true) != null)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    // Body integration owns this frame's shared native slot.
                    // Hold a finished request (and its asset reference) so the
                    // prefetch chooser cannot start the same body twice.
                    if (!string.IsNullOrEmpty(vehicleTypes[i].authoredWheelResource) &&
                        !HasEmbeddedWheelSet(body))
                    {
                        authoredBodiesAwaitingWheels[i] = body;
                        continue;
                    }
                    // Keep the verified pair usable while the upgraded
                    // body's paint is prepared. Otherwise a late import can
                    // restart the entire wait just before a car is due.
                    if (paceVehicleTransitions && Application.isPlaying &&
                        Time.unscaledTime >= parkedCacheAllowedAt &&
                        string.IsNullOrEmpty(vehicleTypes[i].authoredWheelResource))
                    {
                        stagedBodies[i] = new StagedBody
                        {
                            source = body,
                            embedded = HasEmbeddedWheelSet(body)
                        };
                        authoredBodyMaterialPrewarms[i] = StartCoroutine(PrewarmBodyMaterials(i, body));
                        continue;
                    }
#endif
                    CommitAuthoredBody(i, body);
                    if (Application.isPlaying && Time.unscaledTime >= parkedCacheAllowedAt &&
                        prefabs[i] == body &&
                        (vehicleTypes[i].useEmbeddedAuthoredWheels || vehicleTypes[i].convertAuthoredBodyMaterials))
                    {
                        // Build uses authoredBodyResolved as its readiness gate.
                        // Publishing it here lets the same poll perform every
                        // cold conversion before this coroutine's first yield.
                        authoredBodyMaterialPrewarms[i] = StartCoroutine(PrewarmBodyMaterials(i, body));
                    }
                    else
                    {
                        authoredBodyRequests[i] = null;
                        authoredBodyResolved[i] = true;
                    }
                    continue;
                }
                var item = vehicleTypes[i];
                if (bodyImportStages[i] != BodyImportStage.Fallback &&
                    !string.IsNullOrEmpty(item.fallbackAuthoredModelResource))
                {
                    // Keep the completed request as the prefetch sentinel.
                    // Retrying its failed inspection would consume the very
                    // slot needed to start the fallback on a paced phone.
                    bodyImportStages[i] = BodyImportStage.WaitingForFallback;
                    var fallback = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
                        item.fallbackAuthoredModelResource);
                    if (fallback == null) continue;
                    bodyImportStages[i] = BodyImportStage.Fallback;
                    authoredBodyRequests[i] = fallback;
                }
                else
                {
                    authoredBodyRequests[i] = null;
                    authoredBodyResolved[i] = true; // keep legacy fail-safe
                }
            }
        }

        private bool StartAuthoredBodyPrewarm(int i)
        {
            if (i < 0 || i >= vehicleTypes.Length ||
                authoredBodyResolved[i] || authoredBodyRequests[i] != null)
                return false;
            int inFlight = 0;
            for (int j = 0; j < authoredBodyRequests.Length; j++)
            {
                ResourceRequest pendingRequest = authoredBodyRequests[j];
                if (pendingRequest != null && !pendingRequest.isDone) inFlight++;
#if UNITY_ANDROID && !UNITY_EDITOR
                // A wheel request is a real native import too: keep the same
                // two-request peak-memory cap across bodies AND wheels.
                // A completed high-detail body waiting for its wheel is
                // still resident native memory. Count it as ONE admission,
                // even while its wheel request is in flight. This prevents
                // prefetch from filling every slot with other huge bodies.
                ResourceRequest pendingWheel = authoredWheelRequests[j];
                if (authoredBodiesAwaitingWheels[j] != null) inFlight++;
                else if (pendingWheel != null && !pendingWheel.isDone) inFlight++;
#endif
            }
            if (inFlight >= maxConcurrentAuthoredLoads) return false;
            var item = vehicleTypes[i];
            if (string.IsNullOrEmpty(item.authoredModelResource))
            {
                authoredBodyResolved[i] = true;
                return false;
            }
            var request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
                item.authoredModelResource);
            if (request == null) return false;
            authoredBodyRequests[i] = request;
            bodyImportStages[i] = BodyImportStage.Primary;
            return true;
        }

        private uint Next()
        {
            randomState ^= randomState << 13;
            randomState ^= randomState >> 17;
            randomState ^= randomState << 5;
            return randomState;
        }

        private void Shuffle(List<AarisVehiclePoint> candidates)
        {
            for (int i = candidates.Count - 1; i > 0; i--)
            {
                int j = (int)(Next() % (uint)(i + 1));
                var t = candidates[i];
                candidates[i] = candidates[j];
                candidates[j] = t;
            }
        }

        // Draw without replacement within one catalog cycle. Each full
        // cycle represents every validated model in its authored proportion.
        // One RNG draw per accepted bay keeps the seeded locations unchanged.
        private bool TryPickVehicleType(out int which)
        {
            which = -1;
            int total = remainingPicks;
            if (total == 0)
            {
                for (int i = 0; i < vehicleTypes.Length; i++)
                {
                    if (prefabs[i] != null && wheelPrefabs[i] != null)
                    {
                        remainingWeights[i] = vehicleTypes[i].weight;
                        total += remainingWeights[i];
                    }
                }
            }
            if (total <= 0) return false;
            int pick = (int)(Next() % (uint)total);
            for (int i = 0; i < remainingWeights.Length; i++)
            {
                pick -= remainingWeights[i];
                if (pick >= 0) continue;
                remainingWeights[i]--;
                remainingPicks = total - 1;
                which = i;
                return true;
            }
            return false;
        }

        private bool AddPlan(AarisVehiclePoint point, float minimumSeparation)
        {
            Quaternion heading = Quaternion.Euler(0f, point.yaw, 0f);
            Vector3 bay = point.ParkingPosition(heading);
            foreach (var prior in plans)
            {
                float dx = prior.position.x - bay.x, dz = prior.position.z - bay.z;
                if (dx * dx + dz * dz < minimumSeparation * minimumSeparation)
                    return false;
            }
            if (!TryPickVehicleType(out int which)) return false;
            plans.Add(new AarisVehicleRecord
            {
                point = point,
                type = vehicleTypes[which],
                position = bay,
                rotation = heading
            });
            return true;
        }

        private static bool ContainsParkingPoint(Vector3 origin, Vector3 size, float x, float z) =>
            x >= origin.x && x <= origin.x + size.x && z >= origin.z && z <= origin.z + size.z;

        private static Terrain FindTerrain(Terrain[] terrains, float x, float z,
            out Vector3 origin, out Vector3 size)
        {
            origin = size = default;
            if (terrains == null) return null;
            foreach (var terrain in terrains)
            {
                if (terrain == null || !terrain.isActiveAndEnabled) continue;
                TerrainData data = terrain.terrainData;
                if (data == null) continue;
                var p = terrain.transform.position;
                var dimensions = data.size;
                if (!ContainsParkingPoint(p, dimensions, x, z)) continue;
                origin = p;
                size = dimensions;
                return terrain;
            }
            return null;
        }

        private Terrain TerrainAt(float x, float z, out Vector3 origin, out Vector3 size)
        {
            if (terrainCache == null) terrainCache = Terrain.activeTerrains;
            var terrain = FindTerrain(terrainCache, x, z, out origin, out size);
            if (terrain != null || Time.unscaledTime < nextTerrainRefresh)
                return terrain;
            // Detect late-loaded terrain only on a cache miss, never per ray.
            nextTerrainRefresh = Time.unscaledTime + 5f;
            terrainCache = Terrain.activeTerrains;
            return FindTerrain(terrainCache, x, z, out origin, out size);
        }

        private bool HasSupport(Vector3 center, float expected, out float y)
        {
            y = 0f;
            Vector3 rayOrigin = new Vector3(center.x, expected + 3f, center.z);
            Ray supportRay = new Ray(rayOrigin, Vector3.down);
            int hits = AarisPhysicsHitBuffer.Raycast(supportRay, 5f,
                Physics.DefaultRaycastLayers, ref rayHits, 128, out RaycastHit[] supportHits);
            float bestError = 1.05f;
            bool found = false;
            for (int i = 0; i < hits; i++)
            {
                var h = supportHits[i];
                if (h.normal.y < .9781f || h.point.y < SeaLevel + 1.0f) continue; // <=12 deg
                float error = Mathf.Abs(expected - h.point.y);
                if (error >= bestError) continue;
                Collider floor = h.collider;
                if (floor == null || (player != null && floor.transform.IsChildOf(player))) continue;
                bestError = error;
                found = true;
                y = h.point.y;
            }
            return found;
        }

        private bool TryResolve(AarisVehicleRecord record, out Vector3 spot,
            float offsetX = 0f, float offsetZ = 0f)
        {
            spot = default(Vector3);
            var p = record.point;
            // A driven vehicle can be parked miles away from its original
            // marker. Never teleport it back when its physics mesh streams in.
            float x = (record.previouslySpawned ? record.position.x : p.x) + offsetX;
            float z = (record.previouslySpawned ? record.position.z : p.z) + offsetZ;
            var terrain = TerrainAt(x, z, out Vector3 tileOrigin, out Vector3 tileSize);
            if (terrain == null) return false;
            // Terrain.SampleHeight returns a height relative to the Terrain
            // transform, not an absolute Y. Our four native tiles start
            // at -120m: without this correction all authored vehicles fail
            // their +/-2.5m road-height validation before reaching physics.
            float ground = tileOrigin.y +
                terrain.SampleHeight(new Vector3(x, 0f, z));
            float authoredY = record.previouslySpawned ? record.position.y - .71f : p.y;
            // Any fallback stays near the original authored road elevation.
            // At an offset, prefer local terrain as the down-ray floor target,
            // without ever trusting a distant rooftop or tall slope.
            // The terrain-altitude gate applies only to never-driven authored nodes.
            // A parked car on a real bridge/raised road can be far above terrain;
            // its saved position must instead pass the support-ray/corner checks below.
            if (!record.previouslySpawned && Mathf.Abs(ground - authoredY) > 2.5f) return false;
            float expectedY = (offsetX != 0f || offsetZ != 0f) ? ground : authoredY;
            if (!HasSupport(new Vector3(x, 0f, z), expectedY, out float y))
                return false;
            Quaternion angle = record.rotation;
            // Use the identical real-metre envelope as visual model fitting.
            // A 5.42 m pickup must check rear-axle support and wall clearance
            // outside a 4.28 m sedan's parking footprint.
            float widthMetres = Mathf.Clamp(
                record.type.referenceWidthMetres > 0f
                    ? record.type.referenceWidthMetres : 1.88f, 1.65f, 2.15f);
            float lengthMetres = Mathf.Clamp(
                record.type.referenceLengthMetres > 0f
                    ? record.type.referenceLengthMetres : 4.28f, 3.35f, 5.50f);
            var forward = angle * Vector3.forward *
                Mathf.Max(1.42f, lengthMetres * .305f);
            var right = angle * Vector3.right *
                Mathf.Max(.79f, widthMetres * .405f);
            // Avoid allocating a new four-corner array on every streamed
            // car retry. This hot path is polled repeatedly on low-RAM phones.
            for (int corner = 0; corner < 4; corner++)
            {
                Vector3 delta = (corner < 2 ? forward : -forward) +
                    ((corner & 1) == 0 ? right : -right);
                var check = new Vector3(x + delta.x, 0f, z + delta.z);
                // This synchronous probe already found a live tile for its
                // centre. Only corners beyond its bounds need another scan.
                if (!ContainsParkingPoint(tileOrigin, tileSize, check.x, check.z) &&
                    TerrainAt(check.x, check.z, out _, out _) == null) return false;
                if (!HasSupport(check, y, out float localY) ||
                    Mathf.Abs(localY - y) > .37f) return false;
            }
            // Clearance is above the supporting ground so TerrainCollider
            // will not be counted as a vehicle-sized wall.
            Vector3 center = new Vector3(x, y + 1.15f, z);
            bool tallBody = record.type.id == "SUV" ||
                record.type.id == "Van" || record.type.id == "Utility";
            Vector3 halfExtents = new Vector3(
                Mathf.Max(1.14f, widthMetres * .55f),
                tallBody ? .94f : .64f,
                Mathf.Max(2.35f, lengthMetres * .55f));
            // Remote 105 m car previews must not ignore house/wall colliders
            // streamed out beyond the player's 55 m activation radius.
            // Defer uncertain locations until their authored shapes are live;
            // never globally enable distant colliders or inflate the mobile budget.
            if (nearbyColliders != null &&
                nearbyColliders.HasPotentialInactiveObstacle(center, halfExtents, angle))
                return false;
            int count = Physics.OverlapBoxNonAlloc(center, halfExtents,
                collisionHits, angle, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            if (AarisPhysicsHitBuffer.ContainsNonTerrain(collisionHits, count)) return false;
            if (count >= collisionHits.Length)
            {
                // Only a saturated terrain-only sample leaves occupancy undecided.
                Collider[] obstacles = Physics.OverlapBox(center, halfExtents, angle,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                if (AarisPhysicsHitBuffer.ContainsNonTerrain(obstacles, obstacles.Length)) return false;
            }
            spot = new Vector3(x, y + .71f, z);
            return true;
        }

        // Original garage/roadside nodes can be blocked by later building
        // edits. Retain the full five-ray support and inactive-building checks,
        // but try one small adjacent parking location on each later poll.
        // Previously driven cars NEVER shift from their saved parking place.
        private bool TryResolvePlanned(AarisVehicleRecord record, out Vector3 spot)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var profilerScope = k_VehiclePlacement.Auto();
#endif
            // Prefer the surveyed shoulder over the shared marker, which
            // can be several metres up a slope. One primary and at most one
            // fallback probe per attempt. A parked car uses only its saved pose.
            var point = record.point;
            if (!record.previouslySpawned && point.kind == "roadside" &&
                (record.position.x != point.x || record.position.z != point.z))
            {
                if (TryResolve(record, out spot, record.position.x - point.x,
                    record.position.z - point.z)) return true;
                if (record.failedSpawnProbes % 5 == 0)
                {
                    record.failedSpawnProbes++;
                    return TryResolve(record, out spot);
                }
            }
            else if (TryResolve(record, out spot)) return true;
            if (record.previouslySpawned) return false;
            int direction = record.failedSpawnProbes++ & 3;
            Vector3 axis = record.rotation *
                (direction < 2 ? Vector3.right : Vector3.forward);
            float offset = direction % 2 == 0 ? 5.5f : -5.5f;
            return TryResolve(record, out spot, axis.x * offset, axis.z * offset);
        }

        // Imported PBR textures also contain decals/glazing, so strong global
        // recolouring would turn windows and lights into painted plastic. Give
        // dedicated paint slots a full tint and body atlases only a subtle tint.
        // Never recolour the Kenney UV palette or the shared material assets.
        // Premium paint stays readable in low-end Android lighting.
        // No neon, candy hues or flat near-black cars.
        // The deep blue, olive-bronze and teal shades are separated from
        // neutral graphite by at least 0.25 in normalized RGB distance.
        // Muted automotive colours stay legible in the same flat daylight
        // rather than collapsing into four nearly identical grey-blue cars.
        private static readonly Color[] BodyPaintColours =
        {
            new Color(.795f, .755f, .710f, 1f), // warm ceramic pearl
            new Color(.565f, .615f, .680f, 1f), // satin titanium
            new Color(.31f, .36f, .42f, 1f), // graphite blue steel
            new Color(.55f, .14f, .17f, 1f), // deep burgundy
            new Color(.12f, .20f, .47f, 1f), // navy sapphire (midnight finish)
            new Color(.45f, .46f, .24f, 1f), // muted olive (bronze finish)
            new Color(.72f, .63f, .48f, 1f), // antique champagne
            new Color(.11f, .48f, .53f, 1f)  // dark petrol teal (deep marine finish)
        };

        private static int StablePaintVariant(string pointId, string vehicleId)
        {
            // String.GetHashCode is not a persistence key. FNV-1a produces the
            // same colour after streaming out/in and across game launches.
            unchecked
            {
                uint hash = 2166136261u;
                foreach (char c in pointId ?? string.Empty)
                    hash = (hash ^ c) * 16777619u;
                hash = (hash ^ '|') * 16777619u;
                foreach (char c in vehicleId ?? string.Empty)
                    hash = (hash ^ c) * 16777619u;
                return (int)(hash % (uint)BodyPaintColours.Length);
            }
        }

        // Identical on spawn and after damage: one verified paint formula.
        // Quaternius AarisPaint imports as a dark red solid material. Modulating
        // that hue by a blue/silver paint made it look almost black. Dedicated
        // untextured body paint must REPLACE the swatch, not multiply it.
        // Baked atlas textures also contain lamps/windows, so keep those toned.
        internal static Color SelectPaintTint(Material material, Color paint,
            bool bodyAtlas, bool civilianPaint)
        {
            if (UsesAutomotivePaint(material))
                return new Color(paint.r, paint.g, paint.b, 1f);
            Color original = material.GetColor("_BaseColor");
            // Without an explicit paint mask, never tint a shared atlas.
            if (bodyAtlas || civilianPaint) return original;
            Texture baseMap = material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap") : null;
            Color dedicated = baseMap == null || baseMap == Texture2D.whiteTexture
                ? paint : Color.Lerp(original, paint, .85f);
            return new Color(dedicated.r, dedicated.g, dedicated.b, original.a);
        }

        private static void PaintVerifiedBodySlots(List<Renderer> renderers,
            AarisVehicleRecord record)
        {
            Color paint = BodyPaintColours[StablePaintVariant(record.point.id, record.type.id)];
            float metallic = .26f, smoothness = .65f, coat = .42f;
            switch (record.type.id)
            {
                case "Hatchback": metallic = .22f; smoothness = .59f; coat = .44f; break;
                case "SUV": metallic = .25f; smoothness = .61f; coat = .49f; break;
                case "GT": metallic = .31f; smoothness = .59f; coat = .51f; break;
                case "Utility": metallic = .17f; smoothness = .58f; coat = .42f; break;
            }
            var materials = validationMaterials ?? (validationMaterials = new List<Material>(8));
            try
            {
                var block = paintBlock ?? (paintBlock = new MaterialPropertyBlock());
                foreach (var renderer in renderers)
                {
                    if (renderer == null) continue;
                    renderer.GetSharedMaterials(materials);
                    for (int slot = 0; slot < materials.Count; slot++)
                    {
                        Material material = materials[slot];
                        if (material == null || !material.HasProperty("_BaseColor")) continue;
                        bool automotive = UsesAutomotivePaint(material);
                        string label = record.type.SlotLabel(material);
                        bool separatePaint = label.IndexOf("AarisPaint", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool bodyAtlas = label.IndexOf("body_pbr", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool civilianPaint = label.IndexOf("AarisCivilianSurface", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!automotive && (!separatePaint || bodyAtlas || civilianPaint)) continue;
                        block.Clear();
                        renderer.GetPropertyBlock(block, slot);
                        block.SetColor(automotive ? "_AarisPaintColor" : "_BaseColor",
                            SelectPaintTint(material, paint, bodyAtlas, civilianPaint));
                        if (automotive)
                        {
                            block.SetFloat("_AarisPaintMetallic", metallic);
                            block.SetFloat("_AarisPaintSmoothness", smoothness);
                            block.SetFloat("_ClearCoatMask", coat);
                        }
                        else
                        {
                            block.SetFloat("_Metallic", metallic);
                            block.SetFloat("_Smoothness", smoothness);
                        }
                        renderer.SetPropertyBlock(block, slot);
                    }
                }
            }
            finally
            {
                materials.Clear();
                paintBlock?.Clear();
            }
        }

        private void FallBackToVerifiedModel(int index, string reason)
        {
            if (index < 0 || safeBodyPrefabs == null ||
                safeWheelPrefabs == null ||
                safeBodyPrefabs[index] == null || safeWheelPrefabs[index] == null ||
                ReferenceEquals(prefabs[index], safeBodyPrefabs[index]))
                return;
            prefabs[index] = safeBodyPrefabs[index];
            wheelPrefabs[index] = safeWheelPrefabs[index];
            vehicleTypes[index].useEmbeddedAuthoredWheels = false;
            vehicleTypes[index].convertAuthoredBodyMaterials = false;
            vehicleTypes[index].preserveAuthoredUrpMaterials = false;
            Debug.LogWarning("Aaris vehicles: " + vehicleTypes[index].id +
                " authored model failed " + reason +
                "; using verified local car and wheels for future spawns.");
        }

        private bool HasReusableParkedVehicle(AarisVehicleType type,
            GameObject source, GameObject wheels, float now)
        {
            for (int i = parkedCache.Count - 1; i >= 0; i--)
            {
                ParkedVehicle parked = parkedCache[i];
                if (parked.motor != null && parked.expiresAt > now &&
                    ReferenceEquals(parked.type, type) &&
                    parked.body == source && parked.wheels == wheels)
                    return true;
            }
            return false;
        }

        private void EnsurePreparedBodyStagingRoot()
        {
            if (preparedBodyStagingRoot != null) return;
            preparedBodyStagingRoot = new GameObject("Aaris Async Vehicle Body Staging");
            preparedBodyStagingRoot.transform.SetParent(transform, false);
            // Parent inactivity prevents rendering, collisions, animation and
            // OnEnable while Unity prepares this exact authored body.
            preparedBodyStagingRoot.SetActive(false);
        }

        private void ApplyAsyncInstantiateIntegrationBudget()
        {
            if (asyncInstantiateBudgetOverridden) return;
            float current = AsyncInstantiateOperation.GetIntegrationTimeMS();
            if (!(current > AsyncVehicleIntegrationBudgetMs)) return;
            previousAsyncInstantiateIntegrationMs = current;
            AsyncInstantiateOperation.SetIntegrationTimeMS(
                AsyncVehicleIntegrationBudgetMs);
            asyncInstantiateBudgetOverridden = true;
        }

        private void RestoreAsyncInstantiateIntegrationBudget()
        {
            if (!asyncInstantiateBudgetOverridden) return;
            // Respect a different runtime controller if it changed the global
            // value after this request was admitted.
            float current = AsyncInstantiateOperation.GetIntegrationTimeMS();
            if (Mathf.Approximately(current, AsyncVehicleIntegrationBudgetMs))
                AsyncInstantiateOperation.SetIntegrationTimeMS(
                    previousAsyncInstantiateIntegrationMs);
            asyncInstantiateBudgetOverridden = false;
        }

        private bool StartPreparedBodyClone(int typeIndex, float now)
        {
            // Reuse the existing low-memory cooldown: after Android reports
            // pressure, do not recreate hidden speculative geometry for 60 s.
            // Visible/required vehicles still use the ordinary spawn path.
            if (now < parkedCacheAllowedAt ||
                preparedBodyOperation != null || preparedBodyClone != null ||
                typeIndex < 0 || typeIndex >= vehicleTypes.Length ||
                !authoredBodyResolved[typeIndex])
                return false;
#if UNITY_ANDROID && !UNITY_EDITOR
            // This hidden clone is always optional. Under severe thermal
            // pressure save CPU/native-memory headroom for the required visible
            // spawn path instead of doing speculative hierarchy preparation.
            if (AarisAndroidThermalGovernor.SuspendSpeculativePrefetch)
                return false;
#endif

            GameObject source = prefabs[typeIndex];
            GameObject wheels = wheelPrefabs[typeIndex];
            AarisVehicleType type = vehicleTypes[typeIndex];
            if (source == null || wheels == null || type == null ||
                HasReusableParkedVehicle(type, source, wheels, now))
                return false;

            // Snapshot creation is optional native work too. Use the existing
            // global admission slot so prewarm cannot create a new hitch.
            if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                return false;

            EnsurePreparedBodyStagingRoot();
            var parameters = new InstantiateParameters
            {
                parent = preparedBodyStagingRoot.transform,
                worldSpace = false,
                // These Resources prefabs are immutable source assets here;
                // Unity 6 can therefore serialize the snapshot asynchronously.
                originalImmutable = true
            };
            try
            {
                ApplyAsyncInstantiateIntegrationBudget();
                preparedBodyOperation = UnityEngine.Object.InstantiateAsync(
                    source, parameters, CancellationToken.None);
                preparedBodyOperation.priority = -1;
                preparedBodyOperation.allowSceneActivation = false;
                preparedBodySource = source;
                preparedBodyStartedAt = now;
                preparedBodyExpiresAt = now + PreparedBodyLifetimeSeconds;
                AsyncPreparedBodyStarts++;
                return true;
            }
            catch (Exception e)
            {
                preparedBodyOperation = null;
                preparedBodySource = null;
                RestoreAsyncInstantiateIntegrationBudget();
                if (Debug.isDebugBuild)
                    Debug.LogWarning("Aaris vehicles: async body prepare skipped (" +
                        e.GetType().Name + ").");
                return false;
            }
        }

        private void PumpPreparedBodyClone(float now)
        {
            AsyncInstantiateOperation<GameObject> operation = preparedBodyOperation;
            if (operation == null) return;

            if (!operation.isDone)
            {
                if (!operation.allowSceneActivation && operation.IsWaitingForSceneActivation() &&
                    AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                {
                    // Final object integration/Awake runs only after a later
                    // clean rendered-frame admission.
                    operation.allowSceneActivation = true;
                }
                return;
            }

            RestoreAsyncInstantiateIntegrationBudget();
            preparedBodyOperation = null;
            GameObject[] result = operation.Result;
            GameObject ready = result != null && result.Length > 0 ? result[0] : null;
            if (result != null)
            {
                for (int i = 1; i < result.Length; i++)
                    if (result[i] != null) Destroy(result[i]);
            }
            if (ready == null)
            {
                preparedBodySource = null;
                return;
            }
            preparedBodyClone = ready;
            // A nearby plan waiting on this model need not sit through a
            // second 300 ms interval. The normal placement gate still applies.
            nextPoll = Mathf.Min(nextPoll, now);
            preparedBodyExpiresAt = now + PreparedBodyLifetimeSeconds;
        }

        private void ReleasePreparedBodyPreparation(bool reserveTeardownFrame)
        {
            AsyncInstantiateOperation<GameObject> operation = preparedBodyOperation;
            preparedBodyOperation = null;
            if (operation != null)
            {
                if (!operation.isDone)
                    operation.Cancel();
                else
                {
                    GameObject[] result = operation.Result;
                    if (result != null)
                        for (int i = 0; i < result.Length; i++)
                            if (result[i] != null) Destroy(result[i]);
                }
            }
            if (preparedBodyClone != null)
                Destroy(preparedBodyClone);
            preparedBodyClone = null;
            preparedBodySource = null;
            preparedBodyExpiresAt = 0f;
            RestoreAsyncInstantiateIntegrationBudget();
            if (reserveTeardownFrame)
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
        }

        private bool TryConsumePreparedBody(GameObject source, Transform parent,
            out GameObject clone)
        {
            clone = null;
            if (preparedBodyClone == null || source == null ||
                preparedBodySource != source)
                return false;
            clone = preparedBodyClone;
            preparedBodyClone = null;
            preparedBodySource = null;
            preparedBodyExpiresAt = 0f;
            // Reparent(false) keeps the same local transform contract as the
            // synchronous Instantiate(source, root.transform, false) fallback.
            clone.transform.SetParent(parent, false);
            preparedNearObserver = false;
            AsyncPreparedBodyConsumes++;
            return true;
        }

        private int FindPreparedBodyType(Vector3 position,
            Vector3 predictedPosition, float now)
        {
            if (preparedBodyOperation != null || preparedBodyClone != null)
                return -1;

            int bestType = -1;
            float bestDistanceSq = AuthoredPrewarmRadius * AuthoredPrewarmRadius;
            for (int i = 0; i < plans.Count; i++)
            {
                AarisVehicleRecord record = plans[i];
                if (record.visible != null) continue;
                int typeIndex = TypeIndex(record.type);
                if (typeIndex < 0 || !authoredBodyResolved[typeIndex] ||
                    prefabs[typeIndex] == null || wheelPrefabs[typeIndex] == null)
                    continue;
                float distanceSq = (record.position - position).sqrMagnitude;
                if (distanceSq > bestDistanceSq ||
                    HasReusableParkedVehicle(record.type, prefabs[typeIndex],
                        wheelPrefabs[typeIndex], now))
                    continue;
                bestDistanceSq = distanceSq;
                bestType = typeIndex;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Prediction prepares only an invisible clone. Real position still
            // exclusively controls spawning/physics; thermal pressure disables
            // this speculative branch.
            if (bestType < 0 && predictedPosition != position &&
                !AarisAndroidThermalGovernor.SuspendSpeculativePrefetch)
            {
                float predictedBestSq =
                    AuthoredPrewarmRadius * AuthoredPrewarmRadius;
                for (int i = 0; i < plans.Count; i++)
                {
                    AarisVehicleRecord record = plans[i];
                    if (record.visible != null) continue;
                    int typeIndex = TypeIndex(record.type);
                    if (typeIndex < 0 || !authoredBodyResolved[typeIndex] ||
                        prefabs[typeIndex] == null || wheelPrefabs[typeIndex] == null)
                        continue;
                    float distanceSq =
                        (record.position - predictedPosition).sqrMagnitude;
                    if (distanceSq > predictedBestSq ||
                        HasReusableParkedVehicle(record.type, prefabs[typeIndex],
                            wheelPrefabs[typeIndex], now))
                        continue;
                    predictedBestSq = distanceSq;
                    bestType = typeIndex;
                }
            }
#endif
            return bestType;
        }

        // A car can spend the entire approach waiting for a cosmetic import.
        // Start the clock only at real spawn distance, never on prediction.
        // An already committed body must finish its staged material binding.
        // Otherwise the validated, resident car and wheel pair can be driven
        // while the higher-detail request remains live for future spawns.
        private bool CanUseResidentModel(AarisVehicleRecord record, int i)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return record.residentModelDueAt >= 0f && Time.unscaledTime >= record.residentModelDueAt &&
                (authoredBodyMaterialPrewarms[i] == null || stagedBodies[i].source != null) &&
                safeBodyPrefabs[i] != null && safeWheelPrefabs[i] != null &&
                prefabs[i] == safeBodyPrefabs[i] && wheelPrefabs[i] == safeWheelPrefabs[i] &&
                !record.type.useEmbeddedAuthoredWheels && !record.type.convertAuthoredBodyMaterials &&
                !record.type.preserveAuthoredUrpMaterials;
#else
            return false;
#endif
        }

        // A fitted model has no chassis, wheel colliders or gameplay owner yet.
        // Its dimensions and wheel references are local to this one hierarchy.
        private struct VehicleFit
        {
            internal AarisVehicleRecord record;
            internal GameObject root, mesh, source, wheelSource;
            internal Bounds bounds;
            internal AarisResolvedVehicleWheels wheels;
            internal float width;
            internal bool imported;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private VehicleFit pendingFit;
        private float fitExpiresAt;

        private void DiscardFit()
        {
            GameObject root = pendingFit.root;
            pendingFit = default;
            if (root == null) return;
            Destroy(root);
            AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
        }

        private bool CanStageFit(AarisVehicleRecord record, int typeIndex, float distanceSq, float now)
        {
            // Do not defer a car already within reach or repeatedly build
            // a car for a known blocked bay. A warm parked motor always wins.
            // A larger phone can acquire the same one-job frame budget
            // mid-match. Separate fitting from PhysX on those frames too.
            return (paceVehicleTransitions || AarisMobileStreamingFrameGate.PaceOptionalWork) &&
                distanceSq > 12f * 12f &&
                record.failedSpawnProbes == 0 && record.type.useEmbeddedAuthoredWheels &&
                now >= parkedCacheAllowedAt && now >= retryBodyPreparationAt &&
                !AarisAndroidMemoryPressure.RecentPressure &&
                preparedBodyOperation == null &&
                (preparedBodyClone == null || preparedBodySource == prefabs[typeIndex]) &&
                !HasReusableParkedVehicle(record.type, prefabs[typeIndex], wheelPrefabs[typeIndex], now);
        }
#endif

        private bool Build(AarisVehicleRecord record, Vector3 pos)
        {
            int typeIndex = TypeIndex(record.type);
            if (typeIndex < 0 || (!authoredBodyResolved[typeIndex] &&
                !CanUseResidentModel(record, typeIndex))) return false;
            GameObject source = prefabs[typeIndex];
            GameObject wheelSource = wheelPrefabs[typeIndex];
            if (source == null || wheelSource == null) return false;
            if (TryReuseParkedVehicle(record, pos, source, wheelSource))
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                DiscardFit();
#endif
                return true;
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var profilerScope = k_VehicleBuild.Auto();
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            if (pendingFit.record == record && pendingFit.root != null &&
                pendingFit.source == source && pendingFit.wheelSource == wheelSource)
            {
                VehicleFit ready = pendingFit;
                pendingFit = default;
                ready.root.transform.SetPositionAndRotation(pos, record.rotation);
                ready.root.SetActive(true);
                return FinishVehicle(typeIndex, ready);
            }
#endif
            return TryFitVehicle(record, pos, typeIndex, out VehicleFit fit) &&
                FinishVehicle(typeIndex, fit);
        }

        private bool TryFitVehicle(AarisVehicleRecord record, Vector3 pos, int typeIndex,
            out VehicleFit fit)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var profilerScope = k_VehicleFit.Auto();
#endif
            fit = default;
            GameObject source = prefabs[typeIndex];
            GameObject wheelSource = wheelPrefabs[typeIndex];
            if (source == null || wheelSource == null) return false;
            var root = new GameObject("Aaris Vehicle " + record.type.id + " " + record.point.id);
            root.transform.SetParent(transform, false);
            root.transform.SetPositionAndRotation(pos, record.rotation);
            GameObject mesh;
            if (!TryConsumePreparedBody(source, root.transform, out mesh))
                mesh = Instantiate(source, root.transform, false);
            mesh.name = record.type.preserveAuthoredUrpMaterials ||
                record.type.useEmbeddedAuthoredWheels ||
                record.type.convertAuthoredBodyMaterials
                ? "Authored Vehicle Body" : "Local CC0 Car Model";
            mesh.GetComponentsInChildren<Collider>(true, buildColliders);
            for (int i = 0; i < buildColliders.Count; i++)
                if (buildColliders[i] != null) buildColliders[i].enabled = false;
            mesh.GetComponentsInChildren<Renderer>(true, buildRenderers);
            var renderers = buildRenderers;
            if (!HasRenderableVehicleBody(renderers))
            {
                buildColliders.Clear();
                buildRenderers.Clear();
                FallBackToVerifiedModel(typeIndex, "renderer check");
                Destroy(root);
                return false;
            }
            // Kenney Car Kit uses one UV palette atlas. Share ONE URP Lit
            // material across streamed instances; never instantiate new
            // materials per car/per frame.
            if (record.type.useEmbeddedAuthoredWheels ||
                record.type.convertAuthoredBodyMaterials ||
                record.type.preserveAuthoredUrpMaterials)
            {
                ApplyAuthoredMaterials(renderers);
            }
            else if (!record.type.preserveAuthoredUrpMaterials)
            {
                foreach (var renderer in renderers)
                {
                    int submeshes = VisualSubmeshCount(renderer);
                    if (!paletteSlotLayouts.TryGetValue(submeshes, out Material[] materials))
                    {
                        materials = new Material[submeshes];
                        for (int i = 0; i < submeshes; i++) materials[i] = paletteMaterial;
                        paletteSlotLayouts.Add(submeshes, materials);
                    }
                    renderer.sharedMaterials = materials;
                }
            }
            // Scratch buffers must release references after vehicle construction.
            buildMaterialSlots.Clear();
            buildColliders.Clear();
            // Material conversion changes slots, not the hierarchy. Reuse
            // the validated renderers but read their current materials.
            try
            {
                PaintVerifiedBodySlots(renderers, record);
            }
            finally
            {
                buildRenderers.Clear();
            }
            // Inspect the model in chassis space; world-space AABBs change
            // when the authored road marker is rotated 45/90/135 degrees.
            if (!TryGetVisualBoundsLocal(root.transform, out Bounds bounds))
            {
                FallBackToVerifiedModel(typeIndex, "visual bounds");
                Destroy(root);
                return false;
            }
            // Source evidence: five CC0 FBX shells store vehicle length on
            // their Y axis and height on Z. Some Unity FBX importers already
            // convert those axes to Y-up; others retain the raw geometry.
            // Decide from the actual VISIBLE mesh bounds in chassis space,
            // never blindly rotate the sedan, GT or a corrected FBX twice.
            if (bounds.size.y > 2.75f &&
                bounds.size.y > Mathf.Max(bounds.size.x, bounds.size.z) * 1.30f &&
                bounds.size.x > .8f && bounds.size.z > .7f)
            {
                mesh.transform.localRotation =
                    Quaternion.Euler(-90f, 0f, 0f) * mesh.transform.localRotation;
                if (!TryGetVisualBoundsLocal(root.transform, out bounds))
                {
                    FallBackToVerifiedModel(typeIndex, "source axis correction");
                    Destroy(root);
                    return false;
                }
            }
            AarisResolvedVehicleWheels embeddedWheels = record.type.useEmbeddedAuthoredWheels
                ? ResolveEmbeddedWheels(mesh.transform) : default;
            Quaternion measuredRotation = mesh.transform.localRotation;
            if (bounds.size.x > bounds.size.z * 1.1f)
                mesh.transform.localRotation =
                    Quaternion.Euler(0f, 90f, 0f) * mesh.transform.localRotation;
            if (record.type.useEmbeddedAuthoredWheels)
                FaceEmbeddedVehicleForward(root.transform, mesh.transform, embeddedWheels);
            bool rotated = !mesh.transform.localRotation.Equals(measuredRotation);
            if ((rotated && !TryGetVisualBoundsLocal(root.transform, out bounds)) ||
                bounds.size.z < .1f || bounds.size.x < .1f)
            {
                FallBackToVerifiedModel(typeIndex, "model orientation");
                Destroy(root);
                return false;
            }
            // A hatchback, GT and tall SUV must not all be treated as the
            // same 1.88 x 4.28 m sedan. Fit each authored silhouette uniformly
            // inside a reviewed real-metre envelope; never stretch axles,
            // wheels, doors or UVs separately. Terrain corner probes and
            // occupied road clearance use these SAME class-size metres.
            float widthMetres = record.type.referenceWidthMetres > 0f
                ? record.type.referenceWidthMetres : 1.88f;
            float lengthMetres = record.type.referenceLengthMetres > 0f
                ? record.type.referenceLengthMetres : 4.28f;
            widthMetres = Mathf.Clamp(widthMetres, 1.65f, 2.15f);
            lengthMetres = Mathf.Clamp(lengthMetres, 3.35f, 5.50f);
            float scale = Mathf.Min(widthMetres / bounds.size.x,
                lengthMetres / bounds.size.z);
            if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0f)
            {
                FallBackToVerifiedModel(typeIndex, "invalid model scale");
                Destroy(root);
                return false;
            }
            // The CC0 Premium GT has a wider shoulder/mirror envelope
            // than its 4.63 m closed-coupe length. Uniform scaling to the
            // width cap would compress it into a short, toy-like 3.87 m
            // car with a sub-metre roof. Correct lateral width separately
            // ONLY for this verified embedded-wheel model. Crucially,
            // Y and Z use the same ratio: circular rolling tyres remain
            // circular and WheelCollider radius follows the real mesh.
            if (record.type.id == "GT" &&
                record.type.useEmbeddedAuthoredWheels)
            {
                float lateral = Mathf.Clamp(widthMetres / bounds.size.x,
                    .01f, 50f);
                float rolling = Mathf.Clamp(lengthMetres / bounds.size.z,
                    .01f, 50f);
                mesh.transform.localScale = Vector3.Scale(
                    mesh.transform.localScale, new Vector3(lateral, rolling, rolling));
                if (!TryGetVisualBoundsLocal(root.transform, out bounds))
                {
                    FallBackToVerifiedModel(typeIndex, "model scale");
                    Destroy(root);
                    return false;
                }
            }
            else
            {
                float uniform = Mathf.Clamp(scale, .01f, 50f);
                mesh.transform.localScale *= uniform;
                bounds = ScaleVehicleBounds(bounds, mesh.transform.localPosition, uniform);
            }
            // Keep the body centered in chassis X/Z without dropping the
            // tyres to an arbitrary pivot height. Actual authored wheel
            // bottoms subsequently anchor the entire body to the road plane.
            Vector3 measuredPosition = mesh.transform.localPosition;
            mesh.transform.localPosition += new Vector3(0f, .48f, 0f) - bounds.center;
            // A misimported or tilted axle set must NOT silently continue.
            // Without this guard an unsuccessful tyre-ground fit leaves a
            // vehicle hovering or clipping the road while still marked valid.
            // Degrade the art to the existing verified local prefab on the
            // next spawn rather than destroying any saved vehicle state.
            if (record.type.useEmbeddedAuthoredWheels &&
                !AlignEmbeddedTyresToRoad(root.transform, mesh.transform, embeddedWheels))
            {
                FallBackToVerifiedModel(typeIndex, "tyre ground alignment");
                Destroy(root);
                return false;
            }
            // All visible geometry still belongs to this one child of the chassis.
            // Both alignment steps translate it in chassis space, leaving its extents intact.
            bounds.center += mesh.transform.localPosition - measuredPosition;
            // A non-empty renderer is not enough: a broken importer can
            // silently create a 30-cm-tall car or an oversized bus while all
            // earlier wheel material/bounds checks return success. Use the
            // exact final chassis-space mesh dimensions, AFTER source-axis,
            // body scaling and tyre-ground alignment, before creating physics.
            // The original verified fallback kit keeps its legacy footprint.
            bool importedCar = record.type.useEmbeddedAuthoredWheels ||
                record.type.preserveAuthoredUrpMaterials ||
                record.type.convertAuthoredBodyMaterials;
            if (importedCar && !HasPlausibleAuthoredSilhouette(
                    bounds.size, widthMetres, lengthMetres))
            {
                FallBackToVerifiedModel(typeIndex, "unrealistic car silhouette");
                Destroy(root);
                return false;
            }
            fit = new VehicleFit
            {
                record = record, root = root, mesh = mesh, source = source,
                wheelSource = wheelSource, bounds = bounds, wheels = embeddedWheels,
                width = widthMetres, imported = importedCar
            };
            return true;
        }

        private bool FinishVehicle(int typeIndex, in VehicleFit fitted)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var profilerScope = k_VehicleFinish.Auto();
#endif
            AarisVehicleRecord record = fitted.record;
            GameObject root = fitted.root, mesh = fitted.mesh;
            GameObject source = fitted.source, wheelSource = fitted.wheelSource;
            Bounds bounds = fitted.bounds;
            AarisResolvedVehicleWheels embeddedWheels = fitted.wheels;
            float widthMetres = fitted.width;
            bool importedCar = fitted.imported;
            var motor = root.AddComponent<AarisVehicleMotor>();
            motor.ConfigureForSpawn(record.type);
            // After the mesh is recentered to local Y=.48, its size remains
            // valid in chassis space at every road yaw. Align physical shell
            // and wheels to the visible type instead of a generic sedan.
            motor.FitShellAndWheelbase(bounds);
            bool wheelsAttached = record.type.useEmbeddedAuthoredWheels
                ? motor.AttachEmbeddedWheelModels(mesh.transform, embeddedWheels)
                : motor.AttachWheelModels(wheelSource, wheelPaletteMaterial,
                    record.type.preserveAuthoredUrpMaterials);
            if (!wheelsAttached)
            {
                FallBackToVerifiedModel(typeIndex, "wheel attachment");
                Destroy(root);
                return false;
            }
            // Only the genuine FBX chassis banks/squats visually; all four
            // real wheel renderers have already been detached to Rigidbody
            // space by AttachEmbeddedWheelModels. This keeps tire contact and
            // physics fixed while headlights/exhaust follow the body itself.
            // The GT's imported tyre track is wider than its painted shell.
            // Correct only the detached cosmetic body, retaining every wheel
            // centre, collider, suspension value and the 2.08 m fleet footprint.
            if (record.type.id == "GT" && record.type.useEmbeddedAuthoredWheels &&
                record.type.authoredModelResource == "AarisVehicles/PremiumRoadGT/AarisRoadGT" &&
                TryGetVisualBoundsLocal(root.transform, mesh.transform, out Bounds gtShell))
            {
                float fit = Mathf.Clamp(widthMetres /
                    Mathf.Max(.01f, gtShell.size.x), 1f, 1.18f);
                Vector3 gtBodyScale = mesh.transform.localScale;
                mesh.transform.localScale = new Vector3(gtBodyScale.x * fit, gtBodyScale.y, gtBodyScale.z);
            }
            motor.ConfigureBodyDynamics(mesh.transform);
            if (importedCar)
                FitAuthoredGlazing(mesh, root.transform, source, record.type);
            // Do this only after the body was reoriented, scaled, and the
            // authored wheel set passed inspection. Lamp placement is in the
            // same fitted local chassis space as the physical wheelbase.
            Bounds lampBounds = bounds;
            // The detached GT shell is authoritative when measurable. Only
            // scan named body meshes if that measurement is unavailable.
            if (record.type.id == "GT" && record.type.useEmbeddedAuthoredWheels &&
                TryGetVisualBoundsLocal(root.transform, mesh.transform, out Bounds gtLampBounds))
                lampBounds = gtLampBounds;
            else if (record.type.useEmbeddedAuthoredWheels &&
                TryGetAuthoredLampBodyBounds(root.transform, mesh.transform,
                    lampBounds, out Bounds bodyOnly))
                lampBounds = bodyOnly;
            motor.ConfigureExteriorLights(lampBounds,
                headlampGlassMaterial, headlampOnMaterial,
                taillampGlassMaterial, brakeLampMaterial,
                reverseLampMaterial, sharedLampLensMesh, lampBezelMaterial,
                player, record.type.useEmbeddedAuthoredWheels);
            motor.ConfigureRearTyreTraces(skidMarkMaterial);
            motor.ConfigureExhaust(exhaustMaterial, bounds);
            motor.RestoreStreamedDamage(record.damage01);
            motor.ConfigureBodyWear(mesh.transform, BodyPaintColours[
                StablePaintVariant(record.point.id, record.type.id)], record.type);
            // Request only this car type's optional mesh library, after its
            // final imported body, wheels, glass and cabin have been attached.
            if (importedCar && record.type.useEmbeddedAuthoredWheels)
            {
                AttachBrakeCalipers(motor);
                motor.ConfigureMeshLod(player);
            }
            FreshVehicleBuilds++;
            BindVehicle(record, motor, source, wheelSource, bounds);
            return true;
        }

        private bool TryReuseParkedVehicle(AarisVehicleRecord record, Vector3 pos,
            GameObject source, GameObject wheelSource)
        {
            float now = Time.unscaledTime;
            if (now < parkedCacheAllowedAt) return false;
            for (int i = parkedCache.Count - 1; i >= 0; i--)
            {
                ParkedVehicle parked = parkedCache[i];
                // Always match the validated body AND wheel assets. A later
                // fallback must not resurrect a rejected authored import.
                if (parked.motor == null || parked.expiresAt <= now ||
                    !ReferenceEquals(parked.type, record.type) ||
                    parked.body != source || parked.wheels != wheelSource)
                    continue;
                parkedCache.RemoveAt(i);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                using var profilerScope = k_VehicleReuse.Auto();
#endif
                parked.motor.gameObject.name =
                    "Aaris Vehicle " + record.type.id + " " + record.point.id;
                parked.motor.ReactivateParkedVehicle(pos, record.rotation,
                    record.damage01, BodyPaintColours[
                        StablePaintVariant(record.point.id, record.type.id)]);
                ReusedVehicleBuilds++;
                BindVehicle(record, parked.motor, source, wheelSource, parked.bounds);
                return true;
            }
            return false;
        }

        private static void BindVehicle(AarisVehicleRecord record, AarisVehicleMotor motor,
            GameObject source, GameObject wheelSource, Bounds bounds)
        {
            // Suspension places the chassis pivot about 0.71 m above the road.
            AarisSubjectContacts.Register(motor.transform,
                new Vector2(bounds.size.x * .95f, bounds.size.z * .92f),
                .42f, 36f, anchorOffset: -.61f, vehicle: motor);
            record.visible = motor;
            record.builtBody = source;
            record.builtWheels = wheelSource;
            record.builtBounds = bounds;
            if (Debug.isDebugBuild)
            {
                Debug.Log("AARIS_CAR_PLACED " + record.point.id + " " +
                    record.type.id + " " + motor.transform.position.ToString("F2"));
                // One spawn-time source of truth for native Unity QA:
                // compare these actual rendered metres against catalog cars.
                // Debug-only, never a 30/60 FPS render or driving loop cost.
                Debug.Log("AARIS_CAR_RENDER_METRES id=" + record.type.id +
                    " width=" + bounds.size.x.ToString("F2") +
                    " height=" + bounds.size.y.ToString("F2") +
                    " length=" + bounds.size.z.ToString("F2"));
            }
        }

        private void RetireVehicle(AarisVehicleRecord record, float now)
        {
            AarisVehicleMotor motor = record.visible;
            record.visible = null;
            GameObject body = record.builtBody, wheels = record.builtWheels;
            record.builtBody = record.builtWheels = null;
            if (motor == null) return;
            // Colliders and renderers leave the world immediately, even if
            // Unity has to finish a native destruction later in this frame.
            AarisSubjectContacts.Unregister(motor.transform);
            motor.gameObject.SetActive(false);
            if (now < parkedCacheAllowedAt || body == null || wheels == null)
            {
                Destroy(motor.gameObject);
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
                return;
            }
            if (parkedCache.Count >= parkedCacheLimit)
                DestroyOldestParkedVehicle();
            parkedCache.Add(new ParkedVehicle
            {
                motor = motor, type = record.type, body = body,
                wheels = wheels, bounds = record.builtBounds,
                expiresAt = now + ParkedCacheLifetime
            });
        }

        private void DestroyOldestParkedVehicle()
        {
            AarisVehicleMotor oldest = parkedCache[0].motor;
            parkedCache.RemoveAt(0);
            if (oldest == null) return;
            Destroy(oldest.gameObject);
            AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        // A distant observer still polls at 300 ms. A nearby, ready car
        // denied the native slot can catch an intervening free frame.
        // Recheck distance, ownership, clone status and final admission
        // below. A blocked probe does no plan scan or physics work.
        private bool ShouldPollVehicles(float now)
        {
            if (now < nextPoll)
            {
                if (waitingForPlacement == null || !AarisMobileStreamingFrameGate.PaceOptionalWork ||
                    !AarisMobileStreamingFrameGate.CanProbePlacement(
                        AarisMobileStreamingFrameGate.Work.RoadVehicle)) return false;
                waitingForPlacement.nextProbe = now;
            }
            waitingForPlacement = null;
            return true;
        }
#endif

        private void Update()
        {
            // The mobile prewarmer can span multiple rendered frames. Never
            // poll empty plan/type arrays until Setup validates the catalog.
            if (player == null || vehicleTypes == null || prefabs == null) return;
            float now = Time.unscaledTime;
            if (lowMemoryPending)
            {
                parkedCacheAllowedAt = now + 60f;
                lowMemoryPending = false;
                CancelBodyMaterialPrewarms();
                // Drop any hidden preparation while retaining all visible
                // cars and the original shared source assets.
                ReleasePreparedBodyPreparation(true);
#if UNITY_ANDROID && !UNITY_EDITOR
                DiscardFit();
#endif
                return;
            }
            // A cached car and a hidden clone can expire together. Retire
            // one hierarchy at a time, before allowing native integration.
            if (parkedCache.Count > 0 && (now < parkedCacheAllowedAt ||
                parkedCache[0].expiresAt <= now))
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // A timer expiring during scene integration is not a safe
                // teardown slot. Critical memory still drains immediately.
                if (now >= parkedCacheAllowedAt)
                {
                    if (AarisMobileStreamingFrameGate.PaceOptionalWork)
                    {
                        if (!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement()) return;
                    }
                    else if (paceVehicleTransitions && now - parkedCache[0].expiresAt < .5f &&
                        !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) return;
                }
                using var expiryTimer = new AarisMobileStreamingFrameGate.WorkTimer(
                    AarisMobileStreamingFrameGate.Work.VehicleRetirement);
#endif
                DestroyOldestParkedVehicle();
                return;
            }
            if ((preparedBodyClone != null || preparedBodyOperation != null) &&
                now >= preparedBodyExpiresAt)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement()) return;
                using var cloneTimer = new AarisMobileStreamingFrameGate.WorkTimer(
                    AarisMobileStreamingFrameGate.Work.VehicleRetirement);
#endif
                ReleasePreparedBodyPreparation(true);
                return;
            }
            PumpPreparedBodyClone(now);
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!ShouldPollVehicles(now)) return;
#else
            if (now < nextPoll) return;
#endif
            nextPoll = now + .3f;
            int spawnProbes = 0;
            int unloaded = 0;
            buildWindow.Begin(now, ref nextPoll, ref spawnProbes, ref unloaded);
            // One native Transform read per poll, not one per vehicle record.
            Vector3 playerPosition = player.position;
#if UNITY_ANDROID && !UNITY_EDITOR
            // If the player moved away or the nearest slot changed, keep
            // one hidden model at most and retire it on an admitted frame.
            if (pendingFit.record != null && (now >= fitExpiresAt ||
                pendingFit.record.visible != null || pendingFit.root == null ||
                (pendingFit.record.position - playerPosition).sqrMagnitude > LoadRadius * LoadRadius))
            {
                nextPoll = now;
                if (!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement()) return;
                if (now >= fitExpiresAt) retryBodyPreparationAt = now + 2f;
                DiscardFit();
                return;
            }
            // Sample once per existing 300 ms poll; never add Update-time
            // physics, visibility queries, allocations or predictive spawns.
            Vector3 predictedPrewarmPosition = playerPosition;
            if (!buildWindow.Resumed && hasPrewarmSample)
            {
                float elapsed = now - previousPrewarmTime;
                if (elapsed >= 0.15f && elapsed <= 1.5f)
                {
                    Vector3 movement = playerPosition - previousPrewarmPosition;
                    float teleportLimit =
                        VehiclePrewarmTeleportSpeedMetresPerSecond * elapsed;
                    // Treat teleports and resuming a suspended app as resets,
                    // not as demand to import distant, invisible cars.
                    if (movement.sqrMagnitude <= teleportLimit * teleportLimit)
                    {
                        Vector3 velocity = movement / elapsed;
                        if (velocity.sqrMagnitude > 1f)
                            predictedPrewarmPosition += Vector3.ClampMagnitude(
                                velocity, VehiclePrewarmMaxSpeedMetresPerSecond) *
                                VehiclePrewarmLeadSeconds;
                    }
                }
            }
            if (!buildWindow.Resumed)
            {
                previousPrewarmPosition = playerPosition;
                previousPrewarmTime = now;
                hasPrewarmSample = true;
            }
#endif
            int active = 0, built = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Compare pacing to the actual display/target combination, not
            // a fixed 45 FPS threshold. On 60 Hz at target 30 FPS, a healthy
            // 33 ms frame must not be mistaken for an overloaded frame; on
            // 90 Hz at requested 60 FPS the actual pacing can be 45 FPS.
            // The small jitter allowance avoids flipping admission at equality.
            // No visual-range, model-count, resolution or allocation changes.
            bool constrainedFrame = Time.smoothDeltaTime >
                AarisMobileStreamingFrameGate.CurrentPacedFrameBudgetSeconds() * 1.08f;
#else
            const bool constrainedFrame = false;
#endif
            foreach (var record in plans)
            {
                if (record.visible == null) continue;
                float dist2 = (record.visible.transform.position - playerPosition).sqrMagnitude;
                // Never despawn a driven, rolling or collided vehicle.
                if (unloaded < unloadBudgetPerPoll &&
                    dist2 > UnloadRadius * UnloadRadius && record.visible.CanPark)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement())
                    {
                        // Recheck real distance and CanPark on retry. Never
                        // hold a stale victim or change its saved state.
                        nextPoll = now + .05f;
                        return;
                    }
                    using var retireTimer = new AarisMobileStreamingFrameGate.WorkTimer(
                        AarisMobileStreamingFrameGate.Work.VehicleRetirement);
#endif
                    record.position = record.visible.transform.position;
                    record.rotation = record.visible.transform.rotation;
                    record.damage01 = record.visible.Damage01;
                    RetireVehicle(record, now);
                    unloaded++;
                }
                else active++;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Unregistering four WheelColliders still touches PhysX even if
            // the car enters the cache. Keep this poll off the native load slot.
            if (unloaded > 0 && AarisMobileStreamingFrameGate.IsConstrainedDevice())
            {
                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                return;
            }
            if (unloaded > 0 && paceVehicleTransitions) return;
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            // Keep native request ownership even on slow frames. The deadline
            // belongs to the nearby record, never to every car of that type.
            bool deferCosmetics = paceVehicleTransitions && Time.smoothDeltaTime > .065f;
#endif
            PumpAuthoredBodyLoads();
            // Compete for a single new preload slot per poll by actual
            // distance, not the randomized order of the match's garage plans.
            int closestType = -1;
            float closestDistanceSq = AuthoredPrewarmRadius * AuthoredPrewarmRadius;
            foreach (var record in plans)
            {
                float distanceSq = (record.position - playerPosition).sqrMagnitude;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (paceVehicleTransitions)
                {
                    if (record.visible != null || distanceSq > LoadRadius * LoadRadius)
                        record.residentModelDueAt = -1f;
                    else if (deferCosmetics)
                        record.residentModelDueAt = now;
                    else if (record.residentModelDueAt < 0f)
                        record.residentModelDueAt = now + 2f;
                    // A short final approach still gives the authored model
                    // a head start. Tighten once, never slide the deadline.
                    if (record.visible == null && distanceSq < 38f * 38f)
                        record.residentModelDueAt = Mathf.Min(record.residentModelDueAt, now + .45f);
                }
#endif
                if (distanceSq > closestDistanceSq ||
                    (distanceSq == closestDistanceSq && closestType >= 0)) continue;
                int typeIndex = TypeIndex(record.type);
                if (typeIndex < 0 || authoredBodyResolved[typeIndex] ||
                    authoredBodyRequests[typeIndex] != null || record.visible != null) continue;
                closestType = typeIndex;
                closestDistanceSq = distanceSq;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // Prioritize every currently nearby authored car first. Only when
            // none needs a model may one approaching car borrow the SAME async
            // loading slot. Real player position still exclusively controls
            // physics, placement, visibility, load and unload distances.
            if (closestType < 0 && predictedPrewarmPosition != playerPosition)
            {
                // Heat and memory pressure suppress prediction. The
                // actual-position 150 m prewarm remains available.
                if (!AarisAndroidThermalGovernor.SuspendSpeculativePrefetch &&
                    !AarisAndroidMemoryPressure.RecentPressure && now >= parkedCacheAllowedAt)
                {
                    float predictedNearestSq = AuthoredPrewarmRadius * AuthoredPrewarmRadius;
                    foreach (var record in plans)
                    {
                        float distanceSq =
                            (record.position - predictedPrewarmPosition).sqrMagnitude;
                        if (distanceSq > predictedNearestSq) continue;
                        int typeIndex = TypeIndex(record.type);
                        if (typeIndex < 0 || authoredBodyResolved[typeIndex] ||
                            authoredBodyRequests[typeIndex] != null || record.visible != null) continue;
                        closestType = typeIndex;
                        predictedNearestSq = distanceSq;
                    }
                }
            }
            // No speculative imports on sustained slow frames.
            if (deferCosmetics) closestType = -1;
#endif
            // Finish the queued placement without starting a second preload.
            if (!buildWindow.Resumed)
            {
                if (closestType >= 0) StartAuthoredBodyPrewarm(closestType);
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            if (AarisMobileStreamingFrameGate.IsConstrainedDevice())
            {
                // A stationary observer can remain between the 105 m spawn and 150 m
                // prewarm radii indefinitely. Expiry frees the clone, but cannot
                // justify starting the same native work again on the next poll.
                if ((playerPosition - lastPreparationPosition).sqrMagnitude >=
                    PreparationRearmDistance * PreparationRearmDistance)
                    preparedNearObserver = false;
                // Let required placements take the native slots while frames
                // are consistently slow. An already running clone can finish.
                if (!preparedNearObserver && now >= parkedCacheAllowedAt && now >= retryBodyPreparationAt &&
                    pendingFit.record == null &&
                    !AarisAndroidThermalGovernor.SuspendSpeculativePrefetch &&
                    !AarisAndroidMemoryPressure.RecentPressure && !deferCosmetics)
                {
                    int preparedType = FindPreparedBodyType(
                        playerPosition, predictedPrewarmPosition, now);
                    if (preparedType >= 0 && StartPreparedBodyClone(preparedType, now))
                    {
                        lastPreparationPosition = playerPosition;
                        preparedNearObserver = true;
                    }
                }
            }
#endif

            // The catalog is in match plan order, NOT player distance order.
            // On a low-end phone with a two-build budget, always give the
            // closest ready car the first slot, even in a crowded sector.
            // Scan at most 44 immutable plans per attempt; no sorting or GC.
#if UNITY_ANDROID && !UNITY_EDITOR
            // A 300ms vehicle poll can otherwise stack multiple expensive
            // ground-ray and overlap probes on the same low-end CPU frame.
            double spawnProbeSliceStart = Time.realtimeSinceStartupAsDouble;
#endif
            while (built < spawnBudgetPerPoll &&
                   spawnProbes < spawnProbeBudgetPerPoll &&
                   (!constrainedFrame || (built == 0 && spawnProbes < 3)))
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // Never defer the first attempt. Remaining candidates retain
                // their normal retry state for the next 300ms poll; no car,
                // authored detail, visibility radius or collider is removed.
                if (spawnProbes > 0 &&
                    AarisMobileStreamingFrameGate.IsConstrainedDevice() &&
                    Time.realtimeSinceStartupAsDouble - spawnProbeSliceStart >=
                    AndroidSpawnProbeSliceSeconds)
                    break;
#endif
                AarisVehicleRecord record = null;
                int selectedType = -1;
                float nearestDistanceSq = LoadRadius * LoadRadius;
                foreach (var pending in plans)
                {
                    if (pending.visible != null || now < pending.nextProbe) continue;
                    float distanceSq = (pending.position - playerPosition).sqrMagnitude;
                    if (distanceSq > nearestDistanceSq ||
                        (distanceSq == nearestDistanceSq && record != null)) continue;
                    int pendingType = TypeIndex(pending.type);
                    if (pendingType < 0 || (!authoredBodyResolved[pendingType] &&
                        !CanUseResidentModel(pending, pendingType))) continue;
                    nearestDistanceSq = distanceSq;
                    record = pending;
                    selectedType = pendingType;
                }
                if (record == null) break;

                AarisVehicleRecord parkedVictim = null;
                if (active >= MaximumNearbyVehicles)
                {
                    if (unloaded >= unloadBudgetPerPoll) break;
                    parkedVictim = FarthestReplaceableParkedCar(
                        playerPosition, nearestDistanceSq);
                    // If the closest candidate cannot win a slot by 20m,
                    // no farther candidate can win one in this poll either.
                    if (parkedVictim == null) break;
                }

                // Only schedule the follow-up if another candidate exists.
                // Recheck its distance and ownership before any native work.
                if (buildWindow.YieldIfAttempted(spawnBudgetPerPoll, now, ref nextPoll, spawnProbes, unloaded))
                    break;
#if UNITY_ANDROID && !UNITY_EDITOR
                // Never race a synchronous second copy of the same model
                // against async activation. A stuck clone gets a bounded
                // wait, then cancellation on its own frame. The next poll
                // can still fall back to the verified synchronous path.
                if (preparedBodyOperation != null && selectedType >= 0 &&
                    preparedBodySource == prefabs[selectedType] &&
                    !HasReusableParkedVehicle(record.type, preparedBodySource,
                        wheelPrefabs[selectedType], now))
                {
                    if (now - preparedBodyStartedAt >= 1.2f)
                    {
                        if (!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement()) return;
                        // Travel can rearm prefetch while the old request
                        // waits. Let placement win the next polls first.
                        retryBodyPreparationAt = now + 2f;
                        ReleasePreparedBodyPreparation(true);
                    }
                    return;
                }

                if (pendingFit.record != null && (pendingFit.record != record ||
                    pendingFit.source != prefabs[selectedType] ||
                    pendingFit.wheelSource != wheelPrefabs[selectedType]))
                {
                    if (!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement()) return;
                    DiscardFit();
                    nextPoll = now;
                    return;
                }

                // Claim before five ground rays and the overlap checks.
                // A denied frame used to pay for those even though the
                // placement would be discarded and repeated on retry.
                if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.RoadVehicle, due: true))
                {
                    record.nextProbe = now + .15f;
                    // The ordinary 300 ms poll used to swallow this retry.
                    // Avoid repeatedly missing the same free frame under load.
                    if (paceVehicleTransitions || AarisMobileStreamingFrameGate.PaceOptionalWork)
                    {
                        nextPoll = record.nextProbe;
                        waitingForPlacement = record;
                    }
                    break;
                }
                // Include placement, model binding and any parked replacement.
                // Disposal also covers failed probes and rollback paths.
                using var placementTimer = new AarisMobileStreamingFrameGate.WorkTimer(
                    AarisMobileStreamingFrameGate.Work.RoadVehicle);
                if (pendingFit.record == null && CanStageFit(record, selectedType, nearestDistanceSq, now))
                {
                    // Spend this frame on the imported shell only. Keep the
                    // original gameplay car alive. The next poll chooses the
                    // nearest plan again and validates the actual bay before
                    // any motor is registered, activated or evicted.
                    if (!TryFitVehicle(record, record.position, selectedType, out pendingFit))
                    {
                        record.nextProbe = now + 3f;
                        return;
                    }
                    pendingFit.root.SetActive(false);
                    fitExpiresAt = now + 1.2f;
                    nextPoll = now;
                    return;
                }
#endif
                spawnProbes++;
                if (!TryResolvePlanned(record, out Vector3 pos))
                {
                    // Retry the first two adjacent shoulders while the player
                    // is still approaching. Each retry needs a fresh admission.
                    bool retrySoon = !record.previouslySpawned && record.failedSpawnProbes <= 2 &&
                        nearestDistanceSq <= 70f * 70f;
                    record.nextProbe = now + (retrySoon ? .45f : 3f);
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (pendingFit.record == record)
                    {
                        DiscardFit();
                        return;
                    }
#endif
                    continue;
                }
                // A physics wake or another collision may make the selected
                // victim non-parkable while we probe the replacement spot.
                // Refuse to remove a rolling/occupied vehicle.
                if (parkedVictim != null &&
                    (parkedVictim.visible == null || !parkedVictim.visible.CanPark))
                {
                    record.nextProbe = now + .3f;
                    continue;
                }

                // Build the replacement FIRST. A broken authored FBX,
                // invisible renderer or missing wheel geometry can still
                // fail here, even after five-ray placement succeeded.
                // Evicting the old car first would leave the player with
                // zero visible vehicles in a formerly full 10-car stream.
                // A failed build can already have instantiated a hierarchy.
                buildWindow.attempted = true;
                if (!Build(record, pos))
                {
                    record.nextProbe = now + 3.0f;
                    continue;
                }

                if (parkedVictim != null)
                {
                    AarisVehicleMotor retired = parkedVictim.visible;
                    if (retired == null || !retired.CanPark)
                    {
                        // Defensive rollback if physics ownership changed
                        // during Build. Do not destroy/replace an occupied or
                        // moving car. Build assigned this candidate's visible
                        // instance only after the wheel/model checks passed.
                        RetireVehicle(record, now);
                        record.nextProbe = now + .3f;
                        continue;
                    }
                    parkedVictim.position = retired.transform.position;
                    parkedVictim.rotation = retired.transform.rotation;
                    parkedVictim.damage01 = retired.Damage01;
                    parkedVictim.nextProbe = now + 3.0f;
                    RetireVehicle(parkedVictim, now);
                    unloaded++;
                    active--;
                }
                active++;
                built++;
                record.position = pos;
                record.previouslySpawned = true;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (paceVehicleTransitions) break;
#endif
            }
        }

        // Only an unoccupied, stationary car beyond a distance hysteresis
        // can yield a slot. This is a bounded scan of the 44 match plans and
        // never takes away a driver's car or a nearby visible parked model.
        private AarisVehicleRecord FarthestReplaceableParkedCar(
            Vector3 playerPosition, float candidateDistanceSq)
        {
            const float PriorityMarginMetres = 20f;
            float minimumVictimDistance =
                Mathf.Sqrt(candidateDistanceSq) + PriorityMarginMetres;
            float farthestDistanceSq = minimumVictimDistance * minimumVictimDistance;
            AarisVehicleRecord farthest = null;
            foreach (var record in plans)
            {
                AarisVehicleMotor car = record.visible;
                if (car == null || !car.CanPark) continue;
                float distanceSq = (car.transform.position - playerPosition).sqrMagnitude;
                if (distanceSq <= farthestDistanceSq) continue;
                farthest = record;
                farthestDistanceSq = distanceSq;
            }
            return farthest;
        }

        private void OnDestroy()
        {
            CancelBodyMaterialPrewarms();
            ReleasePreparedBodyPreparation(false);
            if (paletteMaterial != null) Destroy(paletteMaterial);
            if (wheelPaletteMaterial != null) Destroy(wheelPaletteMaterial);
            if (headlampGlassMaterial != null) Destroy(headlampGlassMaterial);
            if (headlampOnMaterial != null) Destroy(headlampOnMaterial);
            if (taillampGlassMaterial != null) Destroy(taillampGlassMaterial);
            if (brakeLampMaterial != null) Destroy(brakeLampMaterial);
            if (reverseLampMaterial != null) Destroy(reverseLampMaterial);
            if (lampBezelMaterial != null) Destroy(lampBezelMaterial);
            if (sharedLampLensMesh != null) Destroy(sharedLampLensMesh);
            if (sharedBrakeCaliperMesh != null) Destroy(sharedBrakeCaliperMesh);
            if (sharedBrakeCaliperMaterial != null) Destroy(sharedBrakeCaliperMaterial);
            if (skidMarkMaterial != null) Destroy(skidMarkMaterial);
            if (exhaustMaterial != null) Destroy(exhaustMaterial);
            // These runtime URP conversions are shared among streamed car
            // instances, not imported asset materials. Release exactly the
            // converted copies on scene teardown to avoid native GPU leaks.
            var releasedMaterials = new HashSet<Material>();
            foreach (Material converted in authoredMaterialCache.Values)
            {
                if (!releasedMaterials.Add(converted)) continue;
                if (converted != null) Destroy(converted);
            }
            authoredMaterialCache.Clear();
            originalMaterials.Clear();
            sharedWheelSources.Clear();
            sharedWheelMaterials.Clear();
            sharedWheelKinds.Clear();
            if (glazingMaterial != null) Destroy(glazingMaterial);
            if (cabinMaterial != null) Destroy(cabinMaterial);
            foreach (Mesh cabin in cabinMeshes)
                if (cabin != null) Destroy(cabin);
        }

        // Full map only. Guide a distant landing to the nearest planned
        // garage and shoulder without forcing a load or advertising blocked
        // bays as usable vehicles. The radar still requires a live motor.
        internal bool TryParkingHint(Vector3 origin, bool roadside, out Vector3 position)
        {
            position = default;
            float best = float.PositiveInfinity;
            foreach (var record in plans)
            {
                if (record.visible != null || (record.point.kind == "roadside") != roadside ||
                    (!record.previouslySpawned && record.failedSpawnProbes > 0)) continue;
                Vector3 delta = record.position - origin;
                float squared = delta.x * delta.x + delta.z * delta.z;
                if (squared >= best) continue;
                position = record.position;
                best = squared;
            }
            return best < float.PositiveInfinity;
        }

        internal int CopyMapVehicles(Vector3 origin, float maxDistance, Vector3[] positions)
        {
            int count = 0;
            float limit = maxDistance * maxDistance;
            foreach (var record in plans)
            {
                AarisVehicleMotor motor = record.visible;
                if (motor == null || !motor.isActiveAndEnabled || motor.IsOccupied || motor.IsWrecked) continue;
                Vector3 position = motor.transform.position;
                Vector3 delta = position - origin;
                if (delta.x * delta.x + delta.z * delta.z > limit) continue;
                positions[count++] = position;
                if (count == positions.Length) break;
            }
            return count;
        }

        public AarisVehicleMotor NearestAvailable(Vector3 origin, float maxDistance)
        {
            AarisVehicleMotor nearest = null;
            float best = maxDistance * maxDistance;
            foreach (var record in plans)
            {
                // A disabled Motor can retain a valid parked wheel pose but
                // cannot accept a live driver. Skip it before distance/ground
                // queries and continue seeking other usable cars.
                if (record.visible == null || !record.visible.isActiveAndEnabled ||
                    record.visible.IsOccupied || record.visible.IsWrecked) continue;
                float d = (record.visible.transform.position - origin).sqrMagnitude;
                // An unusable closer car must not hide a safe DRIVE target.
                // Check distance first to avoid wheel-ground probes for far cars.
                if (d >= best || !record.visible.IsSafeToExit) continue;
                best = d;
                nearest = record.visible;
            }
            return nearest;
        }
    }
}
