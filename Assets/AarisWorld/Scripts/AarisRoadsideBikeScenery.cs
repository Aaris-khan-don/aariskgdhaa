using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    /// <summary>
    /// A bounded stream of PARKED motorcycle scenery, not rideable bikes.
    /// Two-wheel driving must never be faked with the four-wheel car motor.
    /// </summary>
    [DefaultExecutionOrder(-60), DisallowMultipleComponent]
    public sealed class AarisRoadsideBikeScenery : MonoBehaviour
    {
        private const string ModelResource = "AarisVehicles/Authored/AarisRoadBike";
        private const string FarModelResource = "AarisVehicles/Authored/AarisRoadBike_LOD1";
        private const string TyreNormalResource = "AarisVehicles/Authored/AarisRoadBikeTyreNormal";
        private const int MaximumVisibleBikes = 3;
        private const float LoadRadius = 45f;
        // Start the same authored model import before it becomes visible.
        // This moves the expensive Resources load out of the scene boot frame.
        private const float PrewarmRadius = 110f;
        private const float UnloadRadius = 66f;
        private readonly List<BikePlan> plans = new List<BikePlan>(18);
        private readonly RaycastHit[] supportHits = new RaycastHit[20];
        private readonly RaycastHit[] denseSupportHits = new RaycastHit[96];
        private readonly Collider[] blockingHits = new Collider[24];
        private readonly Collider[] denseBlockingHits = new Collider[96];
        private readonly Material[] surfaces = new Material[8];
        private readonly Material[] paintVariants = new Material[4];
        // Pool at most three original motorcycle rigs instead of destroying
        // and re-importing their meshes every time the player changes roads.
        private readonly Stack<GameObject> parkedBikePool =
            new Stack<GameObject>(MaximumVisibleBikes);
        private readonly Dictionary<GameObject, BikeVisualCache> bikeVisuals =
            new Dictionary<GameObject, BikeVisualCache>(MaximumVisibleBikes);
        // Every clone of this one authored prefab normally has the same source
        // surface order. Keep the four immutable paint layouts after the first
        // build rather than allocating them again for each streamed bike.
        private Material[][][] cachedBikePaintLayouts;
        private Material[][] cachedBikePrefabMaterials;
        private readonly List<Material> bikeSourceScratch = new List<Material>(8);
        private Transform player;
        private AarisNearbyColliders nearbyColliders;
        private GameObject bikeSource;
        private ResourceRequest bikePrewarm;
        private GameObject bikeFarSource;
        private ResourceRequest bikeFarPrewarm;
        private bool bikeFarResolved;
        private Texture2D tyreNormal;
        private ResourceRequest tyreNormalRequest;
        private bool tyreNormalResolved;
        // A material-integration slice may span several frames on budget GPUs.
        // Never render a bike with a partially initialized material palette.
        private bool bikeMaterialsReady;
        // A GameObject deactivate stops the staged coroutine, but keeps the
        // imported motorcycle source. Track that job to allow a safe restart.
        private Coroutine bikeMaterialsBuild;
        private float nextPoll;
#if UNITY_ANDROID && !UNITY_EDITOR
        // Predict only the OPTIONAL scenery asset import, never bike visibility,
        // placement or collision. Keep samples across the existing 0.4s poll.
        private const float BikePrewarmLeadSeconds = 1.25f;
        private const float BikePrewarmMaxSpeedMetresPerSecond = 28f;
        private const float BikePrewarmTeleportSpeedMetresPerSecond = 45f;
        private Vector3 previousPrewarmPosition;
        private float previousPrewarmTime;
        private bool hasPrewarmSample;
#endif
        private bool lowMemoryPending;
        private float poolAllowedAt;

        private sealed class BikePlan
        {
            internal AarisVehiclePoint point;
            internal GameObject visible;
            internal float nextProbe;
        }

        private sealed class BikeVisualCache
        {
            internal Renderer[] renderers;
            internal Transform meshRoot;
            // Cached original surface slots for all four authored paint finishes.
            // Repainting a recycled bike never instantiates a new Material.
            internal Material[][][] paintLayouts;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer motor)
        {
            if (motor == null || FindFirstObjectByType<AarisRoadsideBikeScenery>() != null)
                return;
            var root = new GameObject("Aaris Roadside Motorcycles (streamed scenery)");
            var scene = motor.gameObject.scene;
            if (root.scene != scene) SceneManager.MoveGameObjectToScene(root, scene);
            root.AddComponent<AarisRoadsideBikeScenery>().player = motor.transform;
        }

        private void Start()
        {
            nearbyColliders = FindFirstObjectByType<AarisNearbyColliders>();
#if UNITY_ANDROID && !UNITY_EDITOR
            // Cars use the exact same authored candidate JSON. Join their
            // shared async request instead of reading it synchronously on
            // the opening map frame. No new bikes or 3D models are created.
            StartCoroutine(LoadRoadPlanAfterAndroidImport());
#else
            LoadRoadPlans(Resources.Load<TextAsset>("AarisVehicles/vehicle_candidates"));
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private System.Collections.IEnumerator LoadRoadPlanAfterAndroidImport()
        {
            yield return null; // render aircraft/terrain before parsing road plans
            yield return AarisVehiclePointManifest.LoadAndroidAsync();
            if (!isActiveAndEnabled) yield break;
            yield return null; // native request completion and JSON parse are separate frames
            LoadRoadPlans(AarisVehiclePointManifest.AndroidCached);
        }
#endif

        private void LoadRoadPlans(TextAsset data)
        {
            if (data == null)
            {
                Debug.LogWarning("Aaris bikes: road nodes missing.");
                enabled = false;
                return;
            }
            AarisVehiclePointsFile file;
            try { file = AarisVehiclePointManifest.ReadPoints(data); }
            catch (Exception e)
            {
                Debug.LogWarning("Aaris bikes: invalid road nodes (" + e.GetType().Name + ").");
                enabled = false;
                return;
            }
            if (file == null || file.schema != 1 || file.sizeMetres != 2000 ||
                file.candidates == null) { enabled = false; return; }
            int index = 0;
            foreach (var point in file.candidates)
            {
                if (point == null || point.kind != "roadside") continue;
                // More authored roads, same maximum of three visible models.
                if (index++ % 2 == 0) plans.Add(new BikePlan { point = point });
            }
        }

        // Desktop and non-budget devices keep the original immediate setup.
        // The iterator creates the exact same assets, but only yields for a
        // budget Android GPU when it has a fresh shared admission slot.
        private void SetupMaterials()
        {
            System.Collections.IEnumerator job = BuildMaterialsAcrossFrames(false);
            while (job.MoveNext()) { }
        }

        private System.Collections.IEnumerator BuildMaterialsAcrossFrames(bool stagger)
        {
            // One imported 64x256 normal tile is shared by every bike and both
            // mesh LODs. It is never generated or loaded per visible instance.
            if (!tyreNormalResolved)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (stagger)
                {
                    while (isActiveAndEnabled && tyreNormalRequest == null)
                    {
                        tyreNormalRequest = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Texture2D>(TyreNormalResource);
                        if (tyreNormalRequest == null) yield return null;
                    }
                    if (!isActiveAndEnabled) yield break;
                    while (!tyreNormalRequest.isDone) yield return null;
                    if (!isActiveAndEnabled) yield break;
                    tyreNormal = tyreNormalRequest.asset as Texture2D;
                    tyreNormalRequest = null;
                }
                else
                {
                    tyreNormal = Resources.Load<Texture2D>(TyreNormalResource);
                }
#else
                tyreNormal = Resources.Load<Texture2D>(TyreNormalResource);
#endif
                tyreNormalResolved = true;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            if (stagger)
            {
                // The vehicle ResourceRequest integration already claimed its
                // frame. Defer the FIRST native URP pair to a fresh admission
                // rather than doing it on the same import-completion frame.
                yield return null;
                while (isActiveAndEnabled &&
                       !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                    yield return null;
                if (!isActiveAndEnabled) yield break;
            }
#endif
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) { enabled = false; yield break; }
            Shader coatShader = AarisShaderCache.Find("Aaris/Mobile Subject Lit");
            if (coatShader == null || !coatShader.isSupported) coatShader = shader;
            Shader paintShader = AarisShaderCache.Find("Aaris/Mobile Automotive Lit");
            if (paintShader == null || !paintShader.isSupported) paintShader = shader;
            Color[] tones = {
                new Color(.073f,.157f,.267f), new Color(.041f,.045f,.050f),
                new Color(.30f,.32f,.34f), new Color(.103f,.112f,.122f),
                new Color(.044f,.041f,.038f), new Color(.20f,.25f,.30f),
                new Color(.38f,.012f,.020f), new Color(.55f,.19f,.018f)
            };
            for (int i = 0; i < surfaces.Length; i++)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // Two existing surface materials per render frame. A yield
                // ensures the next claim cannot spend this frame twice.
                if (stagger && i > 0 && (i & 1) == 0)
                {
                    yield return null;
                    while (isActiveAndEnabled &&
                           !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                        yield return null;
                    if (!isActiveAndEnabled) yield break;
                }
#endif
                surfaces[i] = new Material(i == 0 ? paintShader : (i == 2 || i == 5) ? coatShader : shader)
                {
                    name = "Aaris Road Bike " + i,
                    enableInstancing = true
                };
                surfaces[i].SetColor("_BaseColor", tones[i]);
                if (i == 1 && tyreNormal != null && surfaces[i].HasProperty("_BumpMap"))
                {
                    surfaces[i].SetTexture("_BumpMap", tyreNormal);
                    surfaces[i].SetFloat("_BumpScale", .98f);
                    surfaces[i].EnableKeyword("_NORMALMAP");
                }
                // Keep rubber, satin engine, machined alloy and recessed lens
                // contrast in the same eight immutable shared surface slots.
                surfaces[i].SetFloat("_Metallic",
                    i == 0 ? .26f : i == 2 ? .82f :
                    i == 3 ? .32f : i == 5 ? .14f : .0f);
                surfaces[i].SetFloat("_Smoothness",
                    i == 0 ? .61f : i == 1 ? .13f :
                    i == 2 ? .44f : i == 3 ? .27f :
                    i == 4 ? .14f : i == 5 ? .86f :
                    i == 6 ? .78f : .67f);
                if (i == 5 && surfaces[i].HasProperty("_ClearCoatMask"))
                {
                    surfaces[i].SetFloat("_ClearCoatMask", .62f);
                    surfaces[i].SetFloat("_ClearCoatSmoothness", .86f);
                }
                // Parked, switched-off motorcycles are NOT floodlights.
                // The headlamp uses a bounded reflected sky response. Only
                // the rear lens retains its faint authored red emission.
                if (i == 6)
                {
                    surfaces[i].SetColor("_EmissionColor", tones[i] * .02f);
                    surfaces[i].EnableKeyword("_EMISSION");
                }
            }
            // This is an untextured, dedicated paint surface. The automotive
            // shader owns only its pigment; the seven other surfaces are never
            // opted into its paint model or additional shader keywords.
            if (surfaces[0].HasProperty("_AarisPaintColor"))
            {
                surfaces[0].SetFloat("_AarisPaintMaskMode", 0f);
                surfaces[0].SetFloat("_AarisPaintReferenceLuma", 1f);
                surfaces[0].SetFloat("_AarisPaintMetallic", .26f);
                surfaces[0].SetFloat("_AarisPaintSmoothness", .61f);
                surfaces[0].SetFloat("_ClearCoatMask", .46f);
                surfaces[0].SetFloat("_ClearCoatSmoothness", .83f);
                surfaces[0].SetFloat("_AarisReflectionStrength", .65f);
                surfaces[0].SetFloat("_AarisSpecularAA", .34f);
                surfaces[0].DisableKeyword("_CLEARCOAT");
                surfaces[0].DisableKeyword("_CLEARCOATMAP");
                surfaces[0].EnableKeyword("_AARIS_AUTOMOTIVE_FINISH");
            }
            SetBikePaintColour(surfaces[0], tones[0]);
            // Three extra shared paint finishes; never create a material per bike.
#if UNITY_ANDROID && !UNITY_EDITOR
            // Clear-coat clones do not share the surface-import frame on
            // Snapdragon 680. No texture, paint or shader variant is changed.
            if (stagger)
            {
                yield return null;
                while (isActiveAndEnabled &&
                       !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                    yield return null;
                if (!isActiveAndEnabled) yield break;
            }
#endif
            paintVariants[0] = surfaces[0];
            Color[] paints = {
                tones[0],
                new Color(.23f,.025f,.037f),
                new Color(.08f,.09f,.10f),
                new Color(.03f,.14f,.12f)
            };
            for (int i = 1; i < paintVariants.Length; i++)
            {
                paintVariants[i] = new Material(surfaces[0])
                {
                    name = "Aaris Road Bike Paint " + i,
                    enableInstancing = true
                };
                SetBikePaintColour(paintVariants[i], paints[i]);
            }
            bikeMaterialsReady = true;
        }

        private static void SetBikePaintColour(Material material, Color tone)
        {
            if (material.HasProperty("_AarisPaintColor"))
            {
                material.SetColor("_BaseColor", Color.white);
                material.SetColor("_AarisPaintColor", tone);
            }
            else material.SetColor("_BaseColor", tone);
        }

        private void OnEnable() { Application.lowMemory += OnLowMemory; }

        private void OnDisable()
        {
            Application.lowMemory -= OnLowMemory;
            if (bikeMaterialsBuild != null)
            {
                StopCoroutine(bikeMaterialsBuild);
                bikeMaterialsBuild = null;
            }
            if (bikeMaterialsReady) return;
            // GameObject deactivation interrupts the budgeted coroutine.
            // Discard only its incomplete palette; otherwise its first
            // populated surface blocks a correct rebuild after reactivation.
            // The original vehicle resource and parking plans stay cached.
            for (int i = 1; i < paintVariants.Length; i++)
            {
                if (paintVariants[i] != null) Destroy(paintVariants[i]);
                paintVariants[i] = null;
            }
            paintVariants[0] = null; // alias of surfaces[0], not a second owner
            for (int i = 0; i < surfaces.Length; i++)
            {
                if (surfaces[i] != null) Destroy(surfaces[i]);
                surfaces[i] = null;
            }
        }
        // Android can report low memory during a heavy frame. Release pooled
        // scenery only from Update, never inside the notification callback.
        private void OnLowMemory() { lowMemoryPending = true; }

        private void Update()
        {
            if (lowMemoryPending)
            {
                lowMemoryPending = false;
                poolAllowedAt = Time.unscaledTime + 60f;
                // Only inactive cached rigs are released. Visible motorcycles
                // and all original source assets remain in the live scene.
                while (parkedBikePool.Count > 0)
                {
                    GameObject inactiveBike = parkedBikePool.Pop();
                    if (inactiveBike == null) continue;
                    bikeVisuals.Remove(inactiveBike);
                    Destroy(inactiveBike);
                }
#if UNITY_ANDROID && !UNITY_EDITOR
                // Android low-memory is a critical cleanup frame, even when
                // the pool happens to be empty. The callback can fire before
                // this streamer's Update and before the runtime begins its
                // asynchronous UnloadUnusedAssets pass. Reserve admission
                // globally now, and do not import or instantiate a fresh bike
                // in the very frame we just released native pooled rigs.
                // The ordinary poll will retry; all visible bikes survive.
                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
                return;
#endif
            }
            if (player == null || !enabled) return;
            float now = Time.unscaledTime;
            if (now < nextPoll) return;
            nextPoll = now + .4f;
            Vector3 position = player.position;
#if UNITY_ANDROID && !UNITY_EDITOR
            // A nearby bike shares one authored model. Start its async import
            // before the player reaches the 45m visibility boundary on a fast
            // approach, but never create a bike at the predicted location.
            // Ignore teleports, long app suspends and vertical-only movement.
            Vector3 predictedPrewarmPosition = position;
            if (hasPrewarmSample)
            {
                float elapsed = now - previousPrewarmTime;
                if (elapsed >= 0.2f && elapsed <= 1.5f)
                {
                    Vector3 movement = position - previousPrewarmPosition;
                    movement.y = 0f;
                    float teleportLimit =
                        BikePrewarmTeleportSpeedMetresPerSecond * elapsed;
                    if (movement.sqrMagnitude <= teleportLimit * teleportLimit)
                    {
                        Vector3 velocity = movement / elapsed;
                        if (velocity.sqrMagnitude > 1f)
                            predictedPrewarmPosition += Vector3.ClampMagnitude(
                                velocity, BikePrewarmMaxSpeedMetresPerSecond) *
                                BikePrewarmLeadSeconds;
                    }
                }
            }
            previousPrewarmPosition = position;
            previousPrewarmTime = now;
            hasPrewarmSample = true;
#endif
            if (bikeSource == null)
            {
                if (bikePrewarm == null)
                {
                    // Do not deserialize the multi-mesh vehicle during cold boot,
                    // or when the player is flying far above every parking bay.
                    float warmDistanceSq = PrewarmRadius * PrewarmRadius;
                    foreach (var plan in plans)
                    {
                        Vector3 bay = new Vector3(plan.point.x, plan.point.y, plan.point.z);
                        bool nearbyNow =
                            (bay - position).sqrMagnitude <= warmDistanceSq;
#if UNITY_ANDROID && !UNITY_EDITOR
                        // The real position always wins: prediction grants
                        // only the same one optional async resource request,
                        // with no increased bike count, GPU draws or colliders.
                        bool approaching =
                            predictedPrewarmPosition != position &&
                            (bay - predictedPrewarmPosition).sqrMagnitude <=
                            warmDistanceSq;
                        if (!nearbyNow && !approaching) continue;
#else
                        if (!nearbyNow) continue;
#endif
                        bikePrewarm = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(ModelResource);
                        if (bikePrewarm == null) return; // optional import deferred
                        break;
                    }
                    return;
                }
                if (!bikePrewarm.isDone) return;
#if UNITY_ANDROID && !UNITY_EDITOR
                // URP material setup allocates native resources too; spread it
                // away from optional vehicle and loot model integration.
                if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) return;
#endif
                bikeSource = bikePrewarm.asset as GameObject;
                bikePrewarm = null;
                if (bikeSource == null)
                {
                    Debug.LogWarning("Aaris bikes: motorcycle model missing.");
                    enabled = false;
                    return;
                }
#if UNITY_ANDROID && !UNITY_EDITOR
                if (AarisMobileStreamingFrameGate.IsConstrainedDevice())
                    bikeMaterialsBuild = StartCoroutine(BuildMaterialsAcrossFrames(true));
                else
                    SetupMaterials();
#else
                SetupMaterials();
#endif
                if (!enabled || !bikeMaterialsReady) return;
            }
            // A delayed import cannot expose incomplete URP surfaces on the
            // next 0.4 s poll. The 110 m predictive prewarm remains unchanged.
#if UNITY_ANDROID && !UNITY_EDITOR
            // Re-enable after a partially completed build: admit the first
            // slice again rather than leaving all roadside bikes invisible.
            if (!bikeMaterialsReady && bikeSource != null &&
                bikeMaterialsBuild == null &&
                AarisMobileStreamingFrameGate.IsConstrainedDevice())
                bikeMaterialsBuild = StartCoroutine(BuildMaterialsAcrossFrames(true));
#endif
            if (!bikeMaterialsReady) return;
            // Do not hold onto a completed Unity coroutine handle.
            bikeMaterialsBuild = null;
            if (!bikeFarResolved)
            {
                if (bikeFarPrewarm == null)
                {
                    bikeFarPrewarm = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(FarModelResource);
                    return;
                }
                if (!bikeFarPrewarm.isDone) return;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (!AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild()) return;
#endif
                bikeFarSource = bikeFarPrewarm.asset as GameObject;
                bikeFarPrewarm = null;
                bikeFarResolved = true;
                return;
            }
            int visibleCount = 0, unloaded = 0;
            foreach (var plan in plans)
            {
                if (plan.visible == null) continue;
                if ((plan.visible.transform.position - position).sqrMagnitude >
                    UnloadRadius * UnloadRadius && unloaded == 0)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (!AarisMobileStreamingFrameGate.TryClaimVehicleRetirement())
                    {
                        nextPoll = now + .05f;
                        return;
                    }
                    using var retireTimer = new AarisMobileStreamingFrameGate.WorkTimer(
                        AarisMobileStreamingFrameGate.Work.VehicleRetirement);
#endif
                    GameObject retired = plan.visible;
                    AarisSubjectContacts.Unregister(retired.transform);
                    retired.SetActive(false);
                    // Invariant: visible + pooled never exceeds the original
                    // three-model cap; keep a defensive bound for scene edits.
                    if (Time.unscaledTime >= poolAllowedAt &&
                        parkedBikePool.Count < MaximumVisibleBikes)
                        parkedBikePool.Push(retired);
                    else
                    {
                        bikeVisuals.Remove(retired);
                        Destroy(retired);
#if UNITY_ANDROID && !UNITY_EDITOR
                        AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
#endif
                    }
                    plan.visible = null;
                    unloaded++;
                }
                else visibleCount++;
            }
            BikePlan nearest = null;
            float best = LoadRadius * LoadRadius;
            foreach (var plan in plans)
            {
                if (plan.visible != null || now < plan.nextProbe) continue;
                Vector3 point = new Vector3(plan.point.x, plan.point.y, plan.point.z);
                float d2 = (point - position).sqrMagnitude;
                if (d2 >= best) continue;
                best = d2;
                nearest = plan;
            }
            if (nearest == null) return;
            // Prefer a near-player parked motorcycle when all three slots are
            // full; an 8m hysteresis prevents distance-based thrashing.
            BikePlan parkedVictim = null;
            if (visibleCount >= MaximumVisibleBikes)
            {
                const float PriorityMarginMetres = 8f;
                float minVictimDistance = Mathf.Sqrt(best) + PriorityMarginMetres;
                float farthestDistanceSq = minVictimDistance * minVictimDistance;
                foreach (var plan in plans)
                {
                    if (plan.visible == null) continue;
                    float distanceSq =
                        (plan.visible.transform.position - position).sqrMagnitude;
                    if (distanceSq <= farthestDistanceSq) continue;
                    farthestDistanceSq = distanceSq;
                    parkedVictim = plan;
                }
                if (parkedVictim == null) return;
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            // On constrained GPUs, Destroy releases a retired rig after Update.
            // Do not add a fresh bike hierarchy in that same render frame.
            // Reusing an existing parked/pool rig remains immediate and does
            // not lose the already validated candidate or its original art.
            // Leave nextProbe untouched so the same bay is retried next poll.
            if (unloaded > 0 && parkedVictim == null &&
                parkedBikePool.Count == 0 &&
                AarisMobileStreamingFrameGate.IsConstrainedDevice())
            {
                AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
                return;
            }
#endif
            // The parked model stays until the new bay and real mesh validate.
            nearest.nextProbe = now + 3f;
            if (!TryParkingSpot(nearest.point, out Vector3 spot)) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Pooled-bike movement stays immediate. Gate only a brand-new
            // model, after validating floor and collision placement.
            if (parkedVictim == null && parkedBikePool.Count == 0 &&
                !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
            {
                nearest.nextProbe = now + .4f;
                return;
            }
#endif
            // A parking candidate is fully validated BEFORE moving any bike.
            // Reposition one of the same three original meshes with its
            // deterministic destination paint instead of Instantiate/Destroy.
            GameObject previous = parkedVictim != null ? parkedVictim.visible : null;
            GameObject candidate = parkedVictim != null
                ? ReuseBike(previous, nearest.point, spot)
                : parkedBikePool.Count > 0
                    ? ReuseBike(parkedBikePool.Pop(), nearest.point, spot)
                    : CreateBike(nearest.point, spot);
            if (candidate == null) return;
            if (parkedVictim != null)
            {
                parkedVictim.visible = null;
                parkedVictim.nextProbe = now + 3f;
            }
            nearest.visible = candidate;
        }

        private GameObject ReuseBike(GameObject root, AarisVehiclePoint point,
            Vector3 position)
        {
            if (root == null || !bikeVisuals.TryGetValue(root, out BikeVisualCache cache))
                return null;
            // Disabling first unregisters the BoxCollider. Reposition while
            // inactive, then enable at the already validated ground position.
            // No global Physics.SyncTransforms and no per-swap mesh import.
            root.SetActive(false);
            root.name = "Aaris parked motorcycle " + point.id;
            root.transform.SetPositionAndRotation(position,
                Quaternion.Euler(0f, point.yaw, 0f));
            GroundBikeVisual(cache.meshRoot, position);
            int color = StablePaintIndex(point.id);
            for (int i = 0; i < cache.renderers.Length; i++)
            {
                Renderer renderer = cache.renderers[i];
                Material[] layout = cache.paintLayouts[color][i];
                if (renderer != null && layout != null)
                    renderer.sharedMaterials = layout;
            }
            RegisterBikeContact(root.transform, cache.meshRoot);
            root.SetActive(true);
            return root;
        }

        private bool TryParkingSpot(AarisVehiclePoint point, out Vector3 spot)
        {
            spot = default;
            Quaternion rotation = Quaternion.Euler(0f, point.yaw, 0f);
            Vector3 right = rotation * (Vector3.right * 3.8f);
            for (int side = 1; side >= -1; side -= 2)
            {
                Vector3 origin = new Vector3(point.x, point.y + 3f, point.z)
                    + right * side;
                int count = Physics.RaycastNonAlloc(origin, Vector3.down,
                    supportHits, 7f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                RaycastHit[] floorHits = supportHits;
                if (count >= supportHits.Length)
                {
                    // Saturated NonAlloc results are unordered and incomplete.
                    // Do not hide a valid bike bay just because nearby roads,
                    // terrain seams or houses filled the small hit buffer.
                    count = Physics.RaycastNonAlloc(origin, Vector3.down,
                        denseSupportHits, 7f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore);
                    floorHits = denseSupportHits;
                    if (count >= denseSupportHits.Length)
                    {
                        // Exceptional dense scene only: preserve the same slope
                        // and authored elevation checks on every actual hit.
                        floorHits = Physics.RaycastAll(origin, Vector3.down,
                            7f, Physics.DefaultRaycastLayers,
                            QueryTriggerInteraction.Ignore);
                        count = floorHits.Length;
                    }
                }
                float nearestError = 1.5f;
                Vector3 ground = default;
                bool found = false;
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = floorHits[i];
                    if (hit.collider == null || hit.normal.y < .965f) continue;
                    float error = Mathf.Abs(hit.point.y - point.y);
                    if (error >= nearestError) continue;
                    nearestError = error;
                    ground = hit.point;
                    found = true;
                }
                if (!found) continue;
                Vector3 center = ground + Vector3.up * .79f;
                Vector3 half = new Vector3(.55f,.69f,1.21f);
                if (nearbyColliders != null &&
                    nearbyColliders.HasPotentialInactiveObstacle(center,half,rotation))
                    continue;
                int obstacles = Physics.OverlapBoxNonAlloc(center, half,
                    blockingHits, rotation, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                if (AarisPhysicsHitBuffer.ContainsNonTerrain(blockingHits, obstacles)) continue;
                if (obstacles >= blockingHits.Length)
                {
                    // Never accept a partial overlap set as clear; retry with
                    // preallocated storage before rare complete-query fallback.
                    obstacles = Physics.OverlapBoxNonAlloc(center, half,
                        denseBlockingHits, rotation, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore);
                    if (AarisPhysicsHitBuffer.ContainsNonTerrain(denseBlockingHits, obstacles)) continue;
                    if (obstacles >= denseBlockingHits.Length)
                    {
                        Collider[] foundColliders = Physics.OverlapBox(center, half, rotation,
                            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                        if (AarisPhysicsHitBuffer.ContainsNonTerrain(foundColliders, foundColliders.Length))
                            continue;
                    }
                }
                spot = ground + Vector3.up * .035f;
                return true;
            }
            return false;
        }

        private static int SurfaceIndex(Material source, int fallback)
        {
            if (source == null) return fallback;
            string name = source.name.ToLowerInvariant();
            if (name.Contains("paint")) return 0;
            if (name.Contains("tyre") || name.Contains("rubber")) return 1;
            if (name.Contains("rim") || name.Contains("chrome")) return 2;
            if (name.Contains("engine")) return 3;
            if (name.Contains("seat")) return 4;
            if (name.Contains("headlamp")) return 5;
            if (name.Contains("taillamp")) return 6;
            if (name.Contains("amber")) return 7;
            return fallback;
        }

        private static int StablePaintIndex(string id)
        {
            // Deterministic across Android launches; unlike GetHashCode.
            if (string.IsNullOrEmpty(id)) return 0;
            uint hash = 2166136261u;
            unchecked
            {
                foreach (char c in id) hash = (hash ^ c) * 16777619u;
            }
            return (int)(hash % 4u);
        }

        private static bool HasVisibleBikeMesh(Renderer[] renderers)
        {
            if (renderers == null) return false;
            foreach (var renderer in renderers)
            {
                if (renderer == null || !renderer.enabled ||
                    renderer.forceRenderingOff ||
                    !renderer.gameObject.activeInHierarchy) continue;
                if (renderer is MeshRenderer)
                {
                    var filter = renderer.GetComponent<MeshFilter>();
                    if (filter != null && filter.sharedMesh != null &&
                        filter.sharedMesh.vertexCount > 0) return true;
                }
                else if (renderer is SkinnedMeshRenderer skinned &&
                         skinned.sharedMesh != null &&
                         skinned.sharedMesh.vertexCount > 0) return true;
            }
            return false;
        }

        // Compare the complete original source-material topology before
        // sharing cached layouts. An edited/variant prefab safely falls back
        // to the original per-renderer conversion path.
        private bool MatchesCachedBikeSource(Renderer[] renderers)
        {
            if (cachedBikePaintLayouts == null ||
                cachedBikePrefabMaterials == null ||
                renderers.Length != cachedBikePrefabMaterials.Length)
                return false;
            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer renderer = renderers[r];
                if (renderer == null) return false;
                bikeSourceScratch.Clear();
                // Unity 6 avoids allocating Renderer.sharedMaterials arrays
                // when the caller supplies a reusable List<Material>.
                renderer.GetSharedMaterials(bikeSourceScratch);
                Material[] original = cachedBikePrefabMaterials[r];
                if (original == null || original.Length != bikeSourceScratch.Count)
                    return false;
                for (int i = 0; i < original.Length; i++)
                    if (original[i] != bikeSourceScratch[i]) return false;
            }
            return true;
        }

        private Material[][][] GetBikePaintLayouts(Renderer[] renderers)
        {
            if (MatchesCachedBikeSource(renderers))
                return cachedBikePaintLayouts;

            // Preserve the original authored OBJ usemtl order, including
            // metallic parts, tyre rubber, lamps and four body paint finishes.
            int[] fallbackOrder = {1,2,3,4,0,7,5,6};
            var layouts = new Material[paintVariants.Length][][];
            for (int paint = 0; paint < paintVariants.Length; paint++)
                layouts[paint] = new Material[renderers.Length][];
            // Only the first valid source becomes the reusable cache key.
            // A different topology is rebuilt for that instance, never cached
            // over the original, so paint mapping cannot silently drift.
            Material[][] sourceSlots = cachedBikePaintLayouts == null
                ? new Material[renderers.Length][] : null;
            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer renderer = renderers[r];
                if (renderer == null) continue;
                Material[] source = renderer.sharedMaterials;
                if (sourceSlots != null) sourceSlots[r] = source;
                if (source == null || source.Length == 0) continue;
                var kinds = new int[source.Length];
                for (int i = 0; i < source.Length; i++)
                    kinds[i] = SurfaceIndex(source[i],
                        fallbackOrder[Mathf.Min(i, fallbackOrder.Length - 1)]);
                for (int paint = 0; paint < paintVariants.Length; paint++)
                {
                    Material[] converted = new Material[source.Length];
                    for (int i = 0; i < source.Length; i++)
                    {
                        int kind = kinds[i];
                        converted[i] = kind == 0 ? paintVariants[paint] : surfaces[kind];
                    }
                    layouts[paint][r] = converted;
                }
            }
            if (cachedBikePaintLayouts == null)
            {
                cachedBikePaintLayouts = layouts;
                cachedBikePrefabMaterials = sourceSlots;
            }
            return layouts;
        }

        private static void GroundBikeVisual(Transform visual, Vector3 parkingAnchor)
        {
            if (visual == null) return;
            // Parking keeps its existing 35 mm physics-root clearance. Move
            // only the imported visual, once per placement, after its lean.
            // These tyre support points are authored at y=0 by the generator;
            // a rotated whole-bike AABB includes empty corners below the tyres.
            if (!Physics.Raycast(parkingAnchor + Vector3.up * .25f, Vector3.down,
                out RaycastHit floor, .65f, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore) || floor.normal.y < .965f) return;
            float wheelY = Mathf.Min(
                visual.TransformPoint(new Vector3(0f, 0f, -.735f)).y,
                visual.TransformPoint(new Vector3(0f, 0f, .735f)).y);
            float correction = floor.point.y + .001f - wheelY;
            // A changed import or unrelated surface must not sink the mesh.
            if (Mathf.Abs(correction) <= .08f)
                visual.position += Vector3.up * correction;
        }

        private GameObject CreateBike(AarisVehiclePoint point, Vector3 location)
        {
            var root = new GameObject("Aaris parked motorcycle " + point.id);
            root.transform.SetParent(transform, false);
            root.transform.SetPositionAndRotation(location,
                Quaternion.Euler(0f, point.yaw, 0f));
            GameObject imported = Instantiate(bikeSource, root.transform, false);
            imported.name = "Original sport motorcycle mesh";
            foreach (var sourceCollider in imported.GetComponentsInChildren<Collider>(true))
                sourceCollider.enabled = false;
            Renderer[] renderers = imported.GetComponentsInChildren<Renderer>(true);
            // Renderer count is not proof of a visible motorcycle. Guard
            // against disabled mesh renderers and zero-vertex imports before
            // adding an invisible obstacle to the player's road.
            if (!HasVisibleBikeMesh(renderers))
            {
                Destroy(root);
                return null;
            }
            // Static left-side kickstand pose; do not rotate or tilt the
            // physics root / parking test. Preserve importer axis correction.
            imported.transform.localRotation *= Quaternion.Euler(0f, 0f, 3.5f);
            GroundBikeVisual(imported.transform, location);
            Renderer[] close = renderers;
            Renderer[] distant = null;
            if (bikeFarSource != null)
            {
                GameObject reduced = Instantiate(bikeFarSource, root.transform, false);
                reduced.name = "Road motorcycle distant mesh";
                reduced.transform.SetLocalPositionAndRotation(imported.transform.localPosition,
                    imported.transform.localRotation);
                reduced.transform.localScale = imported.transform.localScale;
                reduced.transform.SetParent(imported.transform, true);
                distant = reduced.GetComponentsInChildren<Renderer>(true);
                if (HasVisibleBikeMesh(distant))
                {
                    foreach (var renderer in distant) renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderers = new Renderer[close.Length + distant.Length];
                    Array.Copy(close, renderers, close.Length);
                    Array.Copy(distant, 0, renderers, close.Length, distant.Length);
                }
                else
                {
                    distant = null;
                    reduced.SetActive(false);
                    Destroy(reduced);
                }
            }
            // One shared URP material per authored surface, reused across
            // all visible bikes. No per-bike Material instances or per-frame GC.
            // This matches OBJ usemtl section order, NOT palette declaration
            // order: Tyre, Rim, Engine, Seat, Paint, Amber, Headlamp, TailLamp.
            int paintIndex = StablePaintIndex(point.id);
            Material[][][] layouts = GetBikePaintLayouts(renderers);
            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer renderer = renderers[r];
                if (renderer == null) continue;
                if (layouts[paintIndex][r] != null)
                    renderer.sharedMaterials = layouts[paintIndex][r];
#if UNITY_ANDROID && !UNITY_EDITOR
                // On low-RAM phones, eight motorcycle material slots do not
                // need eight additional realtime shadow-pass submissions.
                if ((SystemInfo.systemMemorySize > 0 &&
                    SystemInfo.systemMemorySize <= 3072) ||
                    AarisMobileRuntime.UseConstrainedGpuStreamingBudget())
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
#endif
            }
            // Native renderer LOD is free of Update callbacks. Keep visible
            // motorbikes until they are tiny on screen rather than unloading
            // them abruptly at an arbitrary camera-relative distance.
            var lod = root.AddComponent<LODGroup>();
            lod.fadeMode = LODFadeMode.None;
            lod.animateCrossFading = false;
            if (distant == null)
                lod.SetLODs(new[] { new LOD(.012f, renderers) });
            else
                lod.SetLODs(new[] { new LOD(.09f, close), new LOD(.012f, distant) });
            lod.RecalculateBounds();
            var collider = root.AddComponent<BoxCollider>();
            collider.center = new Vector3(0f, .76f, 0f);
            collider.size = new Vector3(.96f, 1.47f, 2.27f);
            bikeVisuals.Add(root, new BikeVisualCache {
                renderers = renderers, meshRoot = imported.transform, paintLayouts = layouts
            });
            RegisterBikeContact(root.transform, imported.transform);
            return root;
        }

        // Also rebind on a direct swap between two parking spots. There may
        // be no intervening LateUpdate to invalidate the old ground plane.
        private static void RegisterBikeContact(Transform root, Transform meshRoot) =>
            AarisSubjectContacts.Register(root, new Vector2(1.10f, 2.35f),
                .24f, 26f, visual: meshRoot, bikeAxleHalfSpan: .735f);

        private void OnDestroy()
        {
            foreach (Material material in surfaces)
                if (material != null) Destroy(material);
            // Paint variant zero aliases surfaces[0], so do not destroy twice.
            for (int i = 1; i < paintVariants.Length; i++)
                if (paintVariants[i] != null) Destroy(paintVariants[i]);
        }
    }
}
