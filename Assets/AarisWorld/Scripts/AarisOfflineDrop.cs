using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>
    /// Offline BR entry: one owner of CharacterController and camera at a time.
    /// This component temporarily suspends the existing on-foot motor and restores it
    /// after actual CollisionFlags.Below / terrain or roof contact. No network code.
    /// </summary>
    [RequireComponent(typeof(AarisThirdPersonPlayer), typeof(CharacterController))]
    // Run after AarisCharacterVisual so the drop snapshots the final rig, including hidden placeholders.
    [DisallowMultipleComponent, DefaultExecutionOrder(225)]
    public sealed class AarisOfflineDrop : MonoBehaviour
    {
        public enum DropPhase { InPlane, Freefall, Opening, Gliding, Landing, Landed }

        [Header("Match flight")]
        [SerializeField, Range(200f, 650f)] private float altitudeAboveTerrain = 420f;
        [SerializeField, Range(25f, 120f)] private float planeSpeed = 76f;
        [SerializeField, Range(10f, 100f)] private float autoDeployHeight = 85f;
        [Header("Aerial movement")]
        [SerializeField, Range(10f, 60f)] private float glideForwardSpeed = 17f;
        [SerializeField, Range(3f, 18f)] private float glideSinkSpeed = 9.5f;
        [SerializeField, Range(10f, 70f)] private float freefallForwardSpeed = 34f;
        [SerializeField, Range(15f, 70f)] private float freefallSlowSink = 25f;
        [SerializeField, Range(20f, 90f)] private float freefallFastSink = 54f;

        private AarisThirdPersonPlayer footMotor;
        private AarisCharacterVisual characterVisual;
        private CharacterController capsule;
        private AarisBattleActions combat;
        private Camera view;
        private AarisBoardingScreen boarding;
        private float dragYaw, dragPitch;
        private AarisOfflineDropHud hud;
        private AarisVehicleSession vehicle;
        private Canvas battleCanvas, weaponCanvas;
        private GraphicRaycaster battleRaycaster, weaponRaycaster;
        private bool battleCanvasWasEnabled, weaponCanvasWasEnabled, combatWasEnabled;
        private bool battleRaycasterWasEnabled, weaponRaycasterWasEnabled, controlsSuspended;
        private bool canopyRequested;
        private float nextHeightSample, nextContactSample;
        private float sampledGroundClearance = float.PositiveInfinity;
        private bool sampledHighView;
        private float noGroundContactSince = -1f;
        private GameObject plane, canopy, preparedCanopy;
#if UNITY_ANDROID && !UNITY_EDITOR
        private GameObject landedCanopy;
        private float retireCanopyAt = -1f;
        private int retiredVisualFrame = -1;
#endif
        private bool planeReady;
        private bool exitPromptOpen;
        private Transform[] propellers;
        private Renderer[] initialPlayerRenderers;
        private bool[] previousRendererStates;
        private Vector3 pathStart, pathEnd, horizontalVelocity, preFlightGroundPosition;
        private Vector3 sweepVelocity;
        private Vector3 planeFlightDirection = Vector3.forward;
        private Quaternion cachedPlayerRotation;
        private Quaternion planeHeadingRotation = Quaternion.identity;
        private float planeMotionPhase;
        private float flightBaseFov, canopyOpenedAt = -10f;
        private Vector3 cameraTravel;
        private float flightProgress, pathDuration, downwardSpeed, yaw, pitch, openingProgress, airborneSince;
        private readonly Plane[] aircraftFrustum = new Plane[6];
        private float nextAircraftVisibilityCheck;
        private float aircraftOutsideViewSince = -1f;
        private const float AircraftCullDistance = 850f;
        private const float AircraftVisualRadius = 50f;
        private int lookFinger = -1;
        internal int LookFingerId => controlsSuspended ? lookFinger : -1;
        internal int MoveFingerId => controlsSuspended && hud != null ? hud.MoveFingerId : -1;
        internal Vector2 LastLookPosition => lastLookPosition;
        private Vector2 lastLookPosition;
        private Vector3 previousMouse;
        private DropPhase phase = DropPhase.InPlane;
        private RaycastHit[] groundHits = new RaycastHit[72];
        private RaycastHit[] cameraHits = new RaycastHit[64];
        // The four native island tiles stay fixed while district detail
        // streams. Cache their extents once, but always sample live heights.
        private struct FlightTile
        {
            internal Terrain terrain;
            internal Vector3 origin, size;
            internal bool Contains(float x, float z) =>
                x >= origin.x && x <= origin.x + size.x &&
                z >= origin.z && z <= origin.z + size.z;
        }
        private FlightTile[] flightTerrains;
        private const float InitialCanopyScale = 0.30f;
        private const float SeaSurfaceHeight = -38.07552f;

        public DropPhase Phase => phase;
        private Vector3 FlightPosition => Vector3.Lerp(pathStart, pathEnd, flightProgress);

        // The transport timeline outlives the local player's ride and the
        // optional flyaway visual. The director uses the same clamped step.
        internal float TransportSeconds { get; private set; }
        internal bool RouteReady => planeReady && pathDuration > 0f;
        internal Vector3 RouteStart => pathStart;
        internal Vector3 RouteEnd => pathEnd;
        internal float RouteSeconds => pathDuration;

        public bool HasLanded => phase == DropPhase.Landed;
        public bool IsFreefall => phase == DropPhase.Freefall;
        internal bool IsRidingAircraft => controlsSuspended && phase == DropPhase.InPlane;
        // A canopy crossing a roof or a ridge can repeatedly cross 115 m.
        // Keep the usual descent threshold, then require 15 m of clearance
        // before switching the terrain, shadows and render target back.
        // Invalid telemetry always releases the aerial cap.
        private static bool UseHighView(bool wasHigh, float clearance) =>
            clearance > (wasHigh ? 115f : 130f) && !float.IsInfinity(clearance);

        internal bool HighAltitudeView => IsRidingAircraft ||
            (controlsSuspended && !HasLanded &&
                ((IsFreefall && Time.time - airborneSince < .2f) || sampledHighView));
        internal bool WaitingForAircraftVisual => IsRidingAircraft && !planeReady;
        // The aircraft crosses several districts before the landing site is
        // known. Keep their always-resident silhouettes. At 200 m the fastest
        // normal dive still has over two seconds before auto deployment, plus
        // the glide. Missing altitude data must never delay a canopy landing.
        // Opening the canopy manually at altitude still crosses multiple
        // districts. The first freefall sample arrives after the eject input.
        internal bool ShouldDeferDistrictDetail => controlsSuspended && !HasLanded &&
            (IsRidingAircraft || (IsFreefall && Time.time - airborneSince < .2f) ||
             ((IsFreefall || IsUnderCanopy) && sampledGroundClearance > 200f &&
              !float.IsInfinity(sampledGroundClearance)));
        // Existing altitude telemetry doubles as the ground-loot prestream signal.
        // Start early enough to fill the nearby area during the final glide.
        internal bool ShouldDeferGroundLoot => controlsSuspended &&
            (IsRidingAircraft || sampledGroundClearance > 70f) && !HasLanded;
        public bool IsUnderCanopy => phase == DropPhase.Opening || phase == DropPhase.Gliding;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer player)
        {
            if (player != null && player.GetComponent<AarisOfflineDrop>() == null)
                player.gameObject.AddComponent<AarisOfflineDrop>();
        }

        private void Awake()
        {
            footMotor = GetComponent<AarisThirdPersonPlayer>();
            if (footMotor != null) footMotor.Flight = this;
            characterVisual = GetComponent<AarisCharacterVisual>();
            capsule = GetComponent<CharacterController>();
            combat = GetComponent<AarisBattleActions>();
            vehicle = GetComponent<AarisVehicleSession>();
            view = footMotor != null ? footMotor.AimCamera : Camera.main;
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            // A player added during Start may render before our own Start.
            if (view != null && isActiveAndEnabled)
            {
                // Commit any close-wall body mask restoration before saving
                // the mask. Disabling the motor later must not reveal a layer.
                if (footMotor != null) footMotor.RestorePlayerCameraVisibility();
                boarding = gameObject.AddComponent<AarisBoardingScreen>();
                boarding.Begin(view);
            }
#endif
        }

        private void EndBoarding()
        {
            if (boarding == null) return;
            boarding.enabled = false; // Restore the exact saved camera before rendering.
            Destroy(boarding);
            boarding = null;
        }

        private void Start()
        {
            if (footMotor == null || capsule == null || view == null)
            {
                Debug.LogError("Aaris offline drop: existing motor, capsule or game camera missing.");
                enabled = false;
                return;
            }
            // AfterSceneLoad bootstrap methods can run in any order. Other
            // systems may have attached the battle, visual and vehicle
            // components AFTER this component's Awake. Refresh once here
            // before suspending their input/camera authority for flight.
            if (combat == null) combat = GetComponent<AarisBattleActions>();
            if (vehicle == null) vehicle = GetComponent<AarisVehicleSession>();
            if (characterVisual == null) characterVisual = GetComponent<AarisCharacterVisual>();
            // Never start aerial transition while driving.
            if (vehicle != null && vehicle.IsDriving) { enabled = false; return; }
            cachedPlayerRotation = transform.rotation;
            preFlightGroundPosition = transform.position;
            initialPlayerRenderers = GetComponentsInChildren<Renderer>(true);
            previousRendererStates = new bool[initialPlayerRenderers.Length];
            for (int i = 0; i < initialPlayerRenderers.Length; i++)
                previousRendererStates[i] = initialPlayerRenderers[i].enabled;

            flightBaseFov = view.fieldOfView;
            controlsSuspended = true;
            combatWasEnabled = combat != null && combat.enabled;
            if (combat != null) { combat.SetFireHeld(false); combat.enabled = false; }
            footMotor.enabled = false;
            // Original combat HUD is retained, only hidden during the drop.
            var battleHud = FindFirstObjectByType<AarisBattleHUD>();
            if (battleHud != null) battleHud.CancelVehicleInputs();
            battleCanvas = battleHud != null ? battleHud.GetComponentInChildren<Canvas>(true) : null;
            var weaponHud = FindFirstObjectByType<AarisWeaponHUD>();
            weaponCanvas = weaponHud != null ? weaponHud.GetComponentInChildren<Canvas>(true) : null;
            battleRaycaster = battleCanvas != null ? battleCanvas.GetComponent<GraphicRaycaster>() : null;
            weaponRaycaster = weaponCanvas != null ? weaponCanvas.GetComponent<GraphicRaycaster>() : null;
            battleCanvasWasEnabled = battleCanvas != null && battleCanvas.enabled;
            weaponCanvasWasEnabled = weaponCanvas != null && weaponCanvas.enabled;
            battleRaycasterWasEnabled = battleRaycaster != null && battleRaycaster.enabled;
            weaponRaycasterWasEnabled = weaponRaycaster != null && weaponRaycaster.enabled;
            if (battleRaycaster != null) battleRaycaster.enabled = false;
            if (weaponRaycaster != null) weaponRaycaster.enabled = false;
            if (battleCanvas != null) battleCanvas.enabled = false;
            if (weaponCanvas != null) weaponCanvas.enabled = false;

            BuildFlightPath();
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            // Keep the opening view covered until the model and HUD are ready.
            StartCoroutine(LoadPlaneAndBeginFlight());
#else
            plane = AarisOfflineDropVisuals.CreatePlane(pathStart,
                planeHeadingRotation, out propellers);
            CompleteFlightSetup();
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
        private IEnumerator LoadPlaneAndBeginFlight()
        {
            // Keep the exact authored high-detail and backup plane assets.
            yield return null;
            ResourceRequest request = Resources.LoadAsync<GameObject>(
                "AarisDrop/CargoPlaneRealistic");
            request.priority = -1;
            yield return request;
            if (!isActiveAndEnabled) yield break;
            GameObject source = request.asset as GameObject;
            bool highDetail = source != null;
            if (!highDetail)
            {
                yield return null;
                request = Resources.LoadAsync<GameObject>("AarisDrop/CargoPlane");
                request.priority = -1;
                yield return request;
                if (!isActiveAndEnabled) yield break;
                source = request.asset as GameObject;
            }
            // The original five URP material resources are loaded ahead of
            // their expensive plane hierarchy/material integration frame.
            yield return AarisOfflineDropVisuals.PrewarmAircraftFinishes();
            if (!isActiveAndEnabled) yield break;
            // The rig request runs in parallel with the plane. Its final
            // clip hydration, graph evaluation and BakeMesh must not share
            // the first interactive flight frame. Never strand a match if a
            // rig fails or a device cannot finish the request in time.
            double rigDeadline = Time.realtimeSinceStartupAsDouble + 4d;
            while (characterVisual != null && characterVisual.isActiveAndEnabled &&
                   !characterVisual.HasWorkingHumanoid && Time.realtimeSinceStartupAsDouble < rigDeadline)
            {
                yield return null;
                if (!isActiveAndEnabled) yield break;
            }
            // Avoid integrating materials and meshes in the async completion frame.
            // The plane is essential: never delay its build waiting on optional
            // cars/houses/Foley, but reserve its NEXT frame so those streamers
            // do not add another native model/renderer integration to it.
            AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialAircraft();
            yield return null;
            if (!isActiveAndEnabled) yield break;
            plane = AarisOfflineDropVisuals.CreatePlane(pathStart,
                planeHeadingRotation, out propellers, source, highDetail, true);
            AarisMobileStreamingFrameGate.ProtectInteraction(
                AarisMobileStreamingFrameGate.FrameActivity.Drop, 1);
            // Do not stack canvas construction and the first world render on
            // the same frame as native hierarchy and material integration.
            yield return null;
            if (!isActiveAndEnabled) yield break;
            CompleteFlightSetup();
        }
#endif

        private void CompleteFlightSetup()
        {
            capsule.enabled = false;
            HidePlayer();
            transform.position = pathStart + Vector3.down * 6f;
            hud = AarisOfflineDropHud.Create(this);
            hud.SetAction("EJECT", true);
            phase = DropPhase.InPlane;
            StartCoroutine(PrepareCanopyForFlight());
            // Before the first flight frame, the saved walking camera is
            // still positioned at the ground spawn. Snap it to the real
            // aircraft once instead of lerping through terrain for seconds.
            // Every subsequent swipe continues through the normal orbit.
            if (view != null)
            {
                GetPlaneCameraPose(out Vector3 initialPosition,
                    out Vector3 initialFocus);
                view.transform.SetPositionAndRotation(initialPosition,
                    Quaternion.LookRotation(initialFocus - initialPosition, Vector3.up));
            }
            previousMouse = Input.mousePosition;
            planeReady = true;
            EndBoarding();
        }

        private IEnumerator PrepareCanopyForFlight()
        {
#if UNITY_ANDROID && !UNITY_EDITOR || (UNITY_EDITOR && AARIS_ASYNC_FLIGHT_QA)
            yield return StartCoroutine(AarisOfflineDropVisuals.PrewarmCanopyPrefab());
#endif
            // Prefetch alone leaves hierarchy creation, material assignment,
            // wing fitting and cord attachment on the deployment frame.
            // Build one inactive instance in a separate available slot.
            yield return null;
            while (isActiveAndEnabled && controlsSuspended &&
                (phase == DropPhase.InPlane || phase == DropPhase.Freefall))
            {
                // The passenger will need this hierarchy on OPEN. Give it a
                // due turn independent of speculative scenery and measure the
                // synchronous setup without ever delaying manual deployment.
                if (AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.FlightVisual, due: true))
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    using var canopyTimer = new AarisMobileStreamingFrameGate.WorkTimer(
                        AarisMobileStreamingFrameGate.Work.FlightVisual);
#endif
                    preparedCanopy = AarisOfflineDropVisuals.CreateElongatedCanopy(transform);
                    preparedCanopy.SetActive(false);
                    yield break;
                }
                yield return null;
            }
        }

        private void BuildFlightPath()
        {
            var terrains = Terrain.activeTerrains;
            float minX = 1000f, maxX = -1000f, minZ = 1000f, maxZ = -1000f;
            float tallest = -50f;
            if (terrains != null && terrains.Length > 0)
            {
                flightTerrains = new FlightTile[terrains.Length];
                for (int i = 0; i < terrains.Length; i++)
                {
                    var terrain = terrains[i];
                    if (terrain == null || terrain.terrainData == null) continue;
                    Vector3 p = terrain.transform.position, s = terrain.terrainData.size;
                    flightTerrains[i] = new FlightTile { terrain = terrain, origin = p, size = s };
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x + s.x);
                    minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z + s.z);
                    for (int a = 0; a <= 4; a++)
                        for (int b = 0; b <= 4; b++)
                        {
                            float x = p.x + s.x * (a / 4f), z = p.z + s.z * (b / 4f);
                            // Terrain.SampleHeight returns terrain-relative Y,
                            // so include the native tile's -120m world origin
                            // before computing actual airplane clearance.
                            tallest = Mathf.Max(tallest,
                                p.y + terrain.SampleHeight(new Vector3(x, 0f, z)));
                        }
                }
            }
            if (maxX <= minX || maxZ <= minZ)
            {
                minX = minZ = -1000f; maxX = maxZ = 1000f;
                tallest = 100f;
            }
            Vector3 center = new Vector3((minX + maxX) * 0.5f,
                tallest + altitudeAboveTerrain, (minZ + maxZ) * 0.5f);
            float heading = Random.Range(0f, Mathf.PI * 2f);
            Vector3 direction = new Vector3(Mathf.Cos(heading), 0f, Mathf.Sin(heading));
            planeFlightDirection = direction.normalized;
            planeHeadingRotation = Quaternion.LookRotation(planeFlightDirection, Vector3.up);
            // Deterministic per-flight phase from the already chosen route.
            // No extra Random calls means loot/spawn random streams stay unchanged.
            planeMotionPhase = heading * 1.73f;
            float halfDistance = Mathf.Min(maxX - minX, maxZ - minZ) * 0.46f;
            pathStart = center - direction * halfDistance;
            pathEnd = center + direction * halfDistance;
            pathDuration = Vector3.Distance(pathStart, pathEnd) / Mathf.Max(1f, planeSpeed);
            yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            // Both starting views look down onto the island. This is the
            // descent orbit. The taller aircraft mount has its own offset.
            pitch = -18f;
        }

        private void Update()
        {
            cameraTravel = Vector3.zero;
#if UNITY_ANDROID && !UNITY_EDITOR
            // The detached model outlives flight authority and may outlive
            // the flyaway plane or a camera replacement.
            if (retireCanopyAt >= 0f && Time.time >= retireCanopyAt && TryReserveRetirement(retireCanopyAt))
                RetireLandedCanopy();
#endif
            if (!planeReady || view == null) return;
            // Keep up to 200 ms of elapsed flight time on slower mobile frames.
            // MoveAirborne below uses bounded capsule sweeps rather than one long step.
            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.20f);
            if (dt <= 0f) return;
            TransportSeconds += dt;
            if (phase == DropPhase.Landed && plane == null) return;
            // A visible departing aircraft keeps flying even after touchdown.
            // Camera/input authority still belongs exclusively to the foot motor.
            if (phase == DropPhase.Landed)
            {
                AdvanceDepartingAircraft(dt);
                return;
            }
            if (!exitPromptOpen) ReadLookInput();
            if (phase == DropPhase.InPlane)
            {
                Vector3 previousAircraftPosition = FlightPosition;
                flightProgress = Mathf.Clamp01(flightProgress + dt / pathDuration);
                Vector3 aircraftPosition = FlightPosition;
                cameraTravel = aircraftPosition - previousAircraftPosition;
                transform.position = aircraftPosition + Vector3.down * 6f;
                if (plane != null)
                {
                    plane.transform.position = aircraftPosition;
                    ApplyPlaneVisualInertia();
                }
                // Boarded telemetry shares the HUD's 0.15s cadence. Sample
                // the existing support query from the tracked player, then
                // restore the aircraft's six-metre vertical offset for ALT.
                if (hud != null && hud.TelemetryDue &&
                    TryGetDistanceToSupport(out float boardingHeight, 1600f))
                {
                    float aircraftHeight = boardingHeight + aircraftPosition.y - transform.position.y;
                    float routeSpeed = Vector3.Distance(pathStart, pathEnd) / Mathf.Max(.01f, pathDuration);
                    hud.SetTelemetry(Mathf.Max(0f, aircraftHeight), routeSpeed * 3.6f, phase);
                }
                if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.F)) OnAction();
                if (flightProgress >= 0.95f) Eject();
            }
            else
            {
                AdvanceDepartingAircraft(dt);
                // At 54 m/s a tenth of a second is 5.4 m. Deployment has a
                // much larger margin, and touchdown always checks the capsule.
                bool sampleHeight = phase == DropPhase.Freefall
                    ? Time.time >= nextHeightSample : hud != null && hud.TelemetryDue;
                float height = 0f;
                bool reliableHeight = !sampleHeight || TryGetDistanceToSupport(out height, 1600f);
                if (sampleHeight)
                {
                    nextHeightSample = Time.time + 0.10f;
                    sampledGroundClearance = reliableHeight ? height : float.PositiveInfinity;
                    sampledHighView = UseHighView(sampledHighView, sampledGroundClearance);
                }
                if (!exitPromptOpen && Input.GetKeyDown(KeyCode.Space) && phase == DropPhase.Freefall)
                    canopyRequested = true;
                if (phase == DropPhase.Freefall)
                {
                    if (sampleHeight && (!reliableHeight || height <= autoDeployHeight))
                        canopyRequested = true;
#if UNITY_ANDROID && !UNITY_EDITOR
                    // The loot and terrain streamers run before this controller.
                    // Reserve the next deployment tick while still in freefall,
                    // reusing the last altimeter reading without an extra cast.
                    if (!canopyRequested && !sampleHeight && Time.time + dt * 1.5f >= nextHeightSample &&
                        sampledGroundClearance <= autoDeployHeight + Mathf.Max(0f, -downwardSpeed) * (.10f + dt))
                        AarisMobileStreamingFrameGate.ProtectInteraction(
                            AarisMobileStreamingFrameGate.FrameActivity.Drop, 1);
#endif
                    if (canopyRequested) OpenCanopy();
                }
                if (phase == DropPhase.Freefall || phase == DropPhase.Opening ||
                    phase == DropPhase.Gliding)
                {
                    Vector3 before = transform.position;
                    SimulateAirborne(dt);
                    // Use the actual displacement after all collision sweeps.
                    // Touchdown and shore recovery already handed off to the motor.
                    if (!HasLanded) cameraTravel = transform.position - before;
                }
                if (sampleHeight && reliableHeight && hud != null)
                    hud.SetTelemetry(height, Mathf.Abs(downwardSpeed) * 3.6f, phase);
            }
        }

        // Screen-space swipe up must lift the view; the orbit uses -pitch,
        // so increasing pitch positions the camera below its focal point.
        // Normalize by screen height for consistent touch response on Android.
        // The transport follows a perfectly straight gameplay path, but a
        // perfectly rigid airframe reads like a toy in a long third-person shot.
        // Add sub-degree deterministic gust response to the VISUAL root only.
        // Authoritative flight direction, ejection momentum and path position
        // remain based on planeFlightDirection, not the perturbed transform.
        private void ApplyPlaneVisualInertia()
        {
            if (plane == null) return;
            float t = Time.unscaledTime + planeMotionPhase;
            float pitchGust = Mathf.Sin(t * 0.47f) * 0.24f +
                Mathf.Sin(t * 1.11f + 0.7f) * 0.08f;
            float rollGust = Mathf.Sin(t * 0.61f + 0.4f) * 0.62f +
                Mathf.Sin(t * 1.37f + 1.2f) * 0.18f;
            plane.transform.rotation = planeHeadingRotation *
                Quaternion.Euler(pitchGust, 0f, rollGust);
        }

        private void AdvanceDepartingAircraft(float dt)
        {
            if (plane == null) return;
            // Ejection retains a visible aircraft that continues to fly away.
            // Keep path authority independent from the visual micro-bank above.
            plane.transform.position += planeFlightDirection * planeSpeed * dt;
            ApplyPlaneVisualInertia();
            if (ShouldRetireAircraft(Time.time) && TryReserveRetirement(aircraftOutsideViewSince + 2f))
                RetireAircraft();
        }

        private bool TryReserveRetirement(float due)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Destroy runs at the end of the frame. Avoid pairing two native
            // hierarchies, a look gesture or an import with this work. Keep
            // the delay bounded even when the thumb stays down.
            if (retiredVisualFrame == Time.frameCount) return false;
            if (AarisMobileStreamingFrameGate.PaceOptionalWork)
            {
                if (Time.time < due + .5f && (AarisMobileStreamingFrameGate.CameraTurning ||
                    AarisMobileStreamingFrameGate.LateFrameBusy)) return false;
                AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();
            }
            retiredVisualFrame = Time.frameCount;
#endif
            return true;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void RetireLandedCanopy()
        {
            if (landedCanopy != null) Destroy(landedCanopy);
            landedCanopy = null;
            retireCanopyAt = -1f;
        }
#endif

        private bool ShouldRetireAircraft(float now)
        {
            if (plane == null || now < nextAircraftVisibilityCheck || view == null) return false;
            nextAircraftVisibilityCheck = now + .25f;
            Vector3 position = plane.transform.position;
            float distanceSquared = (position - view.transform.position).sqrMagnitude;
            if (distanceSquared < AircraftCullDistance * AircraftCullDistance)
            {
                aircraftOutsideViewSince = -1f;
                return false;
            }
            GeometryUtility.CalculateFrustumPlanes(view, aircraftFrustum);
            // Conservative bounds include both the authored body and short
            // wingtip wake. Never pop a visible plane at an arbitrary age.
            bool visible = GeometryUtility.TestPlanesAABB(aircraftFrustum,
                new Bounds(position, Vector3.one * (AircraftVisualRadius * 2f)));
            if (visible)
            {
                aircraftOutsideViewSince = -1f;
                return false;
            }
            if (aircraftOutsideViewSince < 0f) aircraftOutsideViewSince = now;
            return now - aircraftOutsideViewSince >= 2f;
        }

        private void RetireAircraft()
        {
            if (plane != null)
            {
#if UNITY_EDITOR
                if (!Application.isPlaying) DestroyImmediate(plane);
                else Destroy(plane);
#else
                Destroy(plane);
#endif
            }
            plane = null;
            propellers = null;
        }

        private void SimulateAirborne(float elapsed)
        {
            // At >=20 FPS this is one movement step. During a hitch,
            // split capsule motion into safe <=50 ms sweeps, with the full
            // elapsed interval preserved and at most four steps per frame.
            const float MaxSweepSeconds = 0.05f;
            int steps = Mathf.Clamp(Mathf.CeilToInt(elapsed / MaxSweepSeconds), 1, 4);
            float stepDt = elapsed / steps;
            // Input is fixed for this Update. On a slow frame keep every
            // collision sweep without polling eight native keys per sweep.
            Vector2 input = MovementIntent();
            for (int i = 0; i < steps; i++)
            {
                if (phase == DropPhase.Freefall) UpdateFreefall(stepDt, input);
                else if (phase == DropPhase.Opening || phase == DropPhase.Gliding)
                    UpdateGlide(stepDt, input);
                else break; // Once the player lands, stop airborne movement.
            }
        }

        private void ApplyLookDrag(Vector2 pixels)
        {
            Vector2 turn = AarisThirdPersonPlayer.SwipeDegrees(pixels, Screen.height);
            float delta = turn.x;
            float oldPitch = pitch;
            yaw += delta;
            dragYaw += delta;
            pitch = Mathf.Clamp(pitch + turn.y, -55f, phase == DropPhase.InPlane ? 50f : 70f);
            float vertical = pitch - oldPitch;
            dragPitch += vertical;
#if UNITY_ANDROID && !UNITY_EDITOR
            // The early touch pass normally reserves the turn. A quick lift
            // or a coalesced sample can be the only movement of this finger.
            if (delta * delta + vertical * vertical >= 36f)
                AarisMobileStreamingFrameGate.ProtectInteraction(
                    AarisMobileStreamingFrameGate.FrameActivity.Turn, 2);
#endif
        }

        // Android may remove a canceled camera touch without a final Ended
        // sample while the movement thumb remains down. Clear stale ownership
        // so the next valid right-side swipe can acquire the camera.
        private void OnApplicationPause(bool paused)
        {
            if (paused) lookFinger = -1;
            previousMouse = Input.mousePosition;
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) lookFinger = -1;
            previousMouse = Input.mousePosition;
        }

        private void ReadLookInput()
        {
            int touchCount = Input.touchCount;
            if (touchCount > 0)
            {
                if (lookFinger >= 0)
                {
                    // Share PreUpdate's snapshot. A continuing camera finger
                    // needs no second pass over the stick and HUD contacts.
                    bool stillTouching = false;
                    Touch t = default;
                    for (int i = 0; i < touchCount; i++)
                    {
                        t = AarisHudButton.FrameTouch(i);
                        if (t.fingerId != lookFinger) continue;
                        if (AarisThirdPersonPlayer.TryFinishLook(t, lastLookPosition, out Vector2 finalDelta))
                            ApplyLookDrag(finalDelta);
                        stillTouching = t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary;
                        break;
                    }
                    if (!stillTouching) lookFinger = -1;
                    else
                    {
                        if (t.phase == TouchPhase.Moved)
                            ApplyLookDrag(AarisThirdPersonPlayer.MoveLook(t, ref lastLookPosition));
                        return;
                    }
                }
                // A replacement may precede the old owner's lift in the array.
                for (int i = 0; i < touchCount; i++)
                {
                    Touch t = AarisHudButton.FrameTouch(i);
                    if (t.phase == TouchPhase.Began &&
                        t.position.x > Screen.width * 0.5f &&
                        // EventSystem may not have processed the new touch yet
                        // this frame; reserve the actual EJECT / OPEN rectangle
                        // before ownership can be handed to camera look.
                        (hud == null || !hud.CapturesScreenPosition(t.position)) &&
                        (EventSystem.current == null ||
                         !EventSystem.current.IsPointerOverGameObject(t.fingerId)))
                    {
                        lookFinger = t.fingerId;
                        lastLookPosition = t.position;
                        break;
                    }
                }
            }
            else
            {
                lookFinger = -1;
                if (Input.GetMouseButton(1))
                {
                    Vector3 delta = Input.mousePosition - previousMouse;
                    ApplyLookDrag(new Vector2(delta.x, delta.y));
                }
                previousMouse = Input.mousePosition;
            }
        }

        private Vector2 MovementIntent()
        {
            if (exitPromptOpen) return Vector2.zero;
            Vector2 keyboard = new Vector2(
                (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1f : 0f) -
                (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f),
                (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1f : 0f) -
                (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1f : 0f));
            if (keyboard.sqrMagnitude > 0.01f) return Vector2.ClampMagnitude(keyboard, 1f);
            return hud != null ? hud.MoveInput : Vector2.zero;
        }

        private void UpdateFreefall(float dt, Vector2 input)
        {
            // Camera pitch is a VIEW preference, not a dive command.
            // Previously looking up/down during freefall changed the
            // player's fall rate and forward motion, making touch look feel
            // inverted and unpredictable. Only deliberate left-stick forward
            // input accelerates the dive; free-look remains independent.
            bool fastDive = input.y > 0.75f;
            float targetSink = fastDive ? -freefallFastSink : -freefallSlowSink;
            Quaternion heading = Quaternion.Euler(0f, yaw, 0f);
            Vector3 forward = heading * Vector3.forward;
            Vector3 right = heading * Vector3.right;
            Vector3 desired = (forward * Mathf.Max(0.28f, input.y) * freefallForwardSpeed
                + right * input.x * 15f) * (fastDive ? 0.62f : 1f);
            IntegrateFlight(desired, 40f, targetSink, 35f, dt);
            transform.rotation = Quaternion.Slerp(transform.rotation,
                heading, 1f - Mathf.Exp(-4f * dt));
            MoveAirborne(dt);
        }

        private void UpdateGlide(float dt, Vector2 input)
        {
            if (phase == DropPhase.Opening)
            {
                openingProgress = Mathf.Min(1f, openingProgress + dt / 0.52f);
                if (canopy != null)
                {
                    float s = Mathf.SmoothStep(InitialCanopyScale, 1f, openingProgress);
                    SetCanopyOpeningScale(s);
                }
                if (openingProgress >= 1f) phase = DropPhase.Gliding;
            }
            float steering = input.x;
            yaw += steering * 48f * dt;
            float speed = glideForwardSpeed * Mathf.Lerp(0.68f, 1.15f, (input.y + 1f) * 0.5f);
            Quaternion heading = Quaternion.Euler(0f, yaw, 0f);
            Vector3 forward = heading * Vector3.forward;
            IntegrateFlight(forward * speed, 28f, -glideSinkSpeed, 65f, dt);
            transform.rotation = Quaternion.Slerp(transform.rotation, heading,
                1f - Mathf.Exp(-8f * dt));
            if (canopy != null)
            {
                // Filter pitch and bank together. Resetting pitch to zero
                // before each steering step made the cloth snap on reversals.
                Quaternion bank = Quaternion.Euler(input.y * 5f, 0f, -steering * 17f);
                canopy.transform.localRotation = Quaternion.Slerp(
                    canopy.transform.localRotation, bank, 1f - Mathf.Exp(-5f * dt));
            }
            MoveAirborne(dt);
        }

        // Keep the terminal speed for the next tick and the HUD. Sweeping
        // at that speed for the whole frame used to brake too early when an
        // opening spanned a long frame, especially after a fast dive.
        internal static float IntegrateSink(ref float speed, float target, float rate, float dt)
        {
            float limit = rate * dt;
            if (limit <= 0f || speed == target) return speed;
            float before = speed;
            speed = Mathf.MoveTowards(before, target, limit);
            return speed + (before - speed) * (.5f * Mathf.Min(1f, Mathf.Abs(target - before) / limit));
        }

        private void IntegrateFlight(Vector3 target, float acceleration, float sink, float rate, float dt)
        {
            sweepVelocity = AarisThirdPersonPlayer.IntegrateVelocity(ref horizontalVelocity,
                target, acceleration, dt);
            sweepVelocity.y = IntegrateSink(ref downwardSpeed, sink, rate, dt);
        }

        private const float SupportRayLift = .75f;
        private const float TouchdownClearance = .48f;

        // The terrain sample cannot see raised roofs and bridges. Reach the
        // full preparation window below the feet from the elevated ray origin.
        private static float LandingProbeLength(float verticalSpeed, out float prepareHeight)
        {
            prepareHeight = TouchdownClearance - verticalSpeed * .14f;
            return SupportRayLift + Mathf.Max(.5f, prepareHeight);
        }

        private void MoveAirborne(float dt)
        {
            if (capsule == null || !capsule.enabled) return;
            Vector3 beforeMove = transform.position;
            Vector3 movement = sweepVelocity * dt;
            Vector3 candidate = beforeMove + movement;
            if (Mathf.Abs(candidate.x) > 975f && Mathf.Abs(candidate.x) > Mathf.Abs(beforeMove.x))
                movement.x = 0f;
            if (Mathf.Abs(candidate.z) > 975f && Mathf.Abs(candidate.z) > Mathf.Abs(beforeMove.z))
                movement.z = 0f;
            CollisionFlags flags = capsule.Move(movement);
            if ((flags & CollisionFlags.Below) != 0 && downwardSpeed < -0.1f)
            {
                // A collider can belong to water or the submerged terrain.
                // Walking resumes only above the same shoreline clearance used
                // by the floor probe and native terrain touchdown.
                if (transform.position.y < SeaSurfaceHeight + 0.35f)
                    RecoverFromOceanFall();
                else
                    Land();
                return;
            }
            if (IsUnderCanopy && downwardSpeed < -0.1f && Time.time >= nextContactSample)
            {
                nextContactSample = Time.time + 0.10f;
                float probeLength = LandingProbeLength(downwardSpeed, out float prepareHeight);
                bool hasSupport = TryGetDistanceToSupport(out float height, probeLength);
#if UNITY_ANDROID && !UNITY_EDITOR
                // Give the landing pose and the first motor update priority
                // over model integration. A missed contact or water recovery
                // cannot keep renewing the reservation at zero altitude.
                if (hasSupport && height > TouchdownClearance && height <= prepareHeight)
                    AarisMobileStreamingFrameGate.ProtectInteraction(
                        AarisMobileStreamingFrameGate.FrameActivity.Drop,
                        Mathf.Clamp(Mathf.CeilToInt(.12f / Time.deltaTime), 1, 15));
#endif
                if (hasSupport && height <= TouchdownClearance)
                {
                    if (noGroundContactSince < 0f) noGroundContactSince = Time.time;
                    if (TryNativeTerrainTouchdown(beforeMove)) return;
                    // ALT 0 over water is not a collider contact. Do not inject
                    // another 0.5 m downward unless a real walkable floor exists.
                    Ray probe = new Ray(transform.position + Vector3.up * 0.75f, Vector3.down);
                    if (Physics.Raycast(probe, out RaycastHit floor, 1.60f,
                            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                        floor.collider != null && !floor.collider.transform.IsChildOf(transform) &&
                        floor.point.y >= SeaSurfaceHeight + 0.35f &&
                        floor.normal.y >= Mathf.Cos(capsule.slopeLimit * Mathf.Deg2Rad) &&
                        (capsule.Move(Vector3.down * 0.50f) & CollisionFlags.Below) != 0)
                    {
                        Land();
                        return;
                    }
                    // The terrain height field or sea plane can report ALT 0
                    // before the physics body has actually touched ground.
                    // A prolonged no-contact glide is a softlock; recover
                    // after normal collision and native ground probes fail.
                    if (Time.time - noGroundContactSince >= 1.25f)
                    {
                        RecoverFromOceanFall();
                        return;
                    }
                }
                else noGroundContactSince = -1f;
            }
            // This offline mode has no swimming logic. Never remain stuck
            // below the ocean with a shore-clamped aerial camera.
            if (transform.position.y < SeaSurfaceHeight - 2f)
                RecoverFromOceanFall();
        }

        private bool TryNativeTerrainTouchdown(Vector3 beforeMove)
        {
            if (flightTerrains == null) return false;
            Vector3 now = transform.position;
            for (int i = 0; i < flightTerrains.Length; i++)
            {
                ref FlightTile surface = ref flightTerrains[i];
                if (!surface.Contains(now.x, now.z)) continue;
                Terrain tile = surface.terrain;
                TerrainData data = tile != null ? tile.terrainData : null;
                if (data == null) continue;
                Vector3 origin = surface.origin, size = surface.size;
                float groundY = origin.y + tile.SampleHeight(now);
                // Only a nearby, walkable, above-water surface qualifies.
                // This bounded correction handles a missed Terrain collider
                // contact without snapping distant airborne players or ocean.
                if (groundY < SeaSurfaceHeight + 0.35f ||
                    now.y > groundY + 0.25f ||
                    now.y < groundY - 1.0f ||
                    beforeMove.y < groundY - 1.0f) continue;
                float u = Mathf.Clamp01((now.x - origin.x) / size.x);
                float v = Mathf.Clamp01((now.z - origin.z) / size.z);
                if (!HasSolidTerrainCell(tile, data, u, v)) continue;
                if (data.GetInterpolatedNormal(u, v).y <
                    Mathf.Cos(capsule.slopeLimit * Mathf.Deg2Rad)) continue;
                capsule.enabled = false;
                transform.position = new Vector3(now.x,
                    groundY + Mathf.Max(0.05f, capsule.skinWidth), now.z);
                capsule.enabled = true;
                Land();
                return true;
            }
            return false;
        }

        private static bool IsTerrainHole(TerrainData data, float u, float v)
        {
            // Height samples still exist underneath a native terrain hole.
            int cells = data.holesResolution;
            return cells <= 0 || data.IsHole(Mathf.Min((int)(u * cells), cells - 1),
                Mathf.Min((int)(v * cells), cells - 1));
        }

        private static bool HasSolidTerrainCell(Terrain tile, TerrainData data, float u, float v)
        {
            return !IsTerrainHole(data, u, v) && tile.gameObject.activeInHierarchy &&
                tile.TryGetComponent(out TerrainCollider solid) && solid.enabled;
        }

        private void RecoverFromOceanFall()
        {
            // Ocean is not traversable in offline mode. Prefer a nearby,
            // walkable shore instead of teleporting across the entire island.
            // The search runs only on ocean recovery, not every gameplay frame.
            Vector3 waterPosition = transform.position;
            capsule.enabled = false;
            bool hasNearbyShore = TryFindNearbyShore(waterPosition, out Vector3 shore);
            if (hasNearbyShore)
            {
                // Recovery should face toward walkable shore, not back out to
                // sea: forward input and the first grounded camera then agree.
                Vector3 inland = shore - waterPosition;
                inland.y = 0f;
                if (inland.sqrMagnitude > 1f)
                {
                    Quaternion inlandFacing = Quaternion.LookRotation(inland, Vector3.up);
                    transform.SetPositionAndRotation(shore, inlandFacing);
                    // RestoreFootControls hands aerial yaw to the ground camera.
                    yaw = inlandFacing.eulerAngles.y;
                }
                else
                    transform.SetPositionAndRotation(shore, cachedPlayerRotation);
            }
            else
                transform.SetPositionAndRotation(preFlightGroundPosition, cachedPlayerRotation);
            capsule.enabled = true;
            // Recovery teleports to a safe position, so there is no impact
            // to pass through to the on-foot landing animation.
            downwardSpeed = 0f;
            Land();
            if (hasNearbyShore)
                Debug.Log("AARIS_DROP_OCEAN_RECOVERY_NEAR_SHORE: safe coastal landing.");
            else
                Debug.LogWarning("AARIS_DROP_OCEAN_RECOVERY: returned to saved on-foot spawn.");
        }

        private bool TryFindNearbyShore(Vector3 waterPosition, out Vector3 shore)
        {
            shore = Vector3.zero;
            if (flightTerrains == null || capsule == null)
                return false;

            // Deterministic bounded rings. Never choose an underwater,
            // dangerously steep or obstructed spot, and never scan the
            // whole map on a low-end Android frame.
            float[] radii = { 0f, 8f, 16f, 32f, 64f, 96f, 144f, 192f };
            const int directions = 16;
            float minNormalY = Mathf.Cos(Mathf.Min(capsule.slopeLimit, 50f) *
                Mathf.Deg2Rad);
            float radius = Mathf.Max(0.05f, capsule.radius);
            float halfSegment = Mathf.Max(0f, capsule.height * 0.5f - radius);
            float clearance = Mathf.Max(0.18f, capsule.skinWidth + 0.12f);
            AarisNearbyColliders cover = footMotor != null ? footMotor.CombatCover : null;
            Vector3 halfExtents = new Vector3(radius, halfSegment + radius, radius);

            // Up to 113 points can hit the same tile in this synchronous search.
            // Recheck on tile changes and every new recovery, including after streaming.
            int checkedTile = -1;
            bool usable = false;
            for (int ring = 0; ring < radii.Length; ring++)
            {
                int count = ring == 0 ? 1 : directions;
                for (int direction = 0; direction < count; direction++)
                {
                    float angle = direction * (Mathf.PI * 2f / directions);
                    float x = waterPosition.x + Mathf.Cos(angle) * radii[ring];
                    float z = waterPosition.z + Mathf.Sin(angle) * radii[ring];
                    for (int i = 0; i < flightTerrains.Length; i++)
                    {
                        ref FlightTile surface = ref flightTerrains[i];
                        if (!surface.Contains(x, z)) continue;
                        Vector3 origin = surface.origin, size = surface.size;
                        float inset = radius + 0.35f;
                        if (x < origin.x + inset || x > origin.x + size.x - inset ||
                            z < origin.z + inset || z > origin.z + size.z - inset)
                            continue;

                        Terrain tile = surface.terrain;
                        if (checkedTile != i)
                        {
                            checkedTile = i;
                            usable = false;
                            if (tile == null || tile.terrainData == null ||
                                !tile.gameObject.activeInHierarchy) continue;
                            TerrainCollider terrainCollider = tile.GetComponent<TerrainCollider>();
                            if (terrainCollider == null || !terrainCollider.enabled) continue;
                            usable = true;
                        }
                        if (!usable) continue;

                        Vector3 sample = new Vector3(x, 0f, z);
                        float ground = origin.y + tile.SampleHeight(sample);
                        if (ground < SeaSurfaceHeight + 1.5f)
                            continue;

                        float u = Mathf.Clamp01((x - origin.x) / size.x);
                        float v = Mathf.Clamp01((z - origin.z) / size.z);
                        TerrainData data = tile.terrainData;
                        if (IsTerrainHole(data, u, v) || data.GetInterpolatedNormal(u, v).y < minNormalY)
                            continue;

                        Vector3 candidate = new Vector3(x, ground + clearance, z);
                        Vector3 center = candidate + capsule.center;
                        // Recovery rings extend beyond the player's active
                        // collider radius. The wall must not reappear around
                        // the capsule after the streamer follows the teleport.
                        if (cover != null &&
                            cover.HasPotentialInactiveObstacle(center, halfExtents, Quaternion.identity))
                            continue;
                        // Check capsule volume before moving the actual player;
                        // this also rejects indoor walls or other blockers.
                        if (Physics.CheckCapsule(center - Vector3.up * halfSegment,
                            center + Vector3.up * halfSegment, radius,
                            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                            continue;

                        shore = candidate;
                        return true;
                    }
                }
            }
            return false;
        }

        private static float SupportProbeLength(float playerY, float support, float rayLength)
        {
            // Only surfaces above the sampled terrain or sea can reduce ALT.
            // Include the lifted origin and a small margin at the lower edge.
            if (support >= playerY) return 0f;
            return Mathf.Min(rayLength, SupportRayLift + (playerY - support) + .05f);
        }

        private float TerrainSupportElevation(Vector3 position)
        {
            float support = SeaSurfaceHeight;
            var terrains = flightTerrains;
            if (terrains != null)
                foreach (var surface in terrains)
                {
                    if (!surface.Contains(position.x, position.z)) continue;
                    Terrain t = surface.terrain;
                    TerrainData data = t != null ? t.terrainData : null;
                    if (data == null) continue;
                    Vector3 p = surface.origin;
                    float elevation = p.y + t.SampleHeight(position);
                    if (elevation <= support) continue;
                    // The analytical floor must not shorten away roofs or
                    // lower ground visible through an opening in the tile.
                    float u = Mathf.Clamp01((position.x - p.x) / surface.size.x);
                    float v = Mathf.Clamp01((position.z - p.z) / surface.size.z);
                    if (HasSolidTerrainCell(t, data, u, v)) support = elevation;
                }
            return support;
        }

        private bool TryGetDistanceToSupport(out float height, float rayLength)
        {
            Vector3 position = transform.position;
            float support = TerrainSupportElevation(position);
            rayLength = SupportProbeLength(position.y, support, rayLength);
            if (rayLength <= 0f)
            {
                height = Mathf.Max(0f, position.y - support);
                return true;
            }
            Ray groundRay = new Ray(position + Vector3.up * SupportRayLift, Vector3.down);
            int n = AarisPhysicsHitBuffer.Raycast(groundRay, rayLength,
                Physics.DefaultRaycastLayers, ref groundHits, 256,
                out RaycastHit[] supportHits);
            for (int i = 0; i < n; i++)
            {
                RaycastHit h = supportHits[i];
                if (h.point.y <= support || h.normal.y < 0.5f || h.point.y > position.y + 0.05f) continue;
                Collider collider = h.collider;
                if (collider == null || collider.transform.IsChildOf(transform)) continue;
                support = h.point.y;
            }
            height = Mathf.Max(0f, position.y - support);
            return true;
        }

        internal void SetExitPrompt(bool open)
        {
            if (!isActiveAndEnabled || HasLanded || exitPromptOpen == open) return;
            // Cancel active touches but keep the flight simulation, automatic
            // ejection and safety deployment running behind the prompt.
            exitPromptOpen = open;
            lookFinger = -1;
            previousMouse = Input.mousePosition;
            if (hud != null) hud.gameObject.SetActive(!open);
        }

        public void OnAction()
        {
            if (!isActiveAndEnabled || exitPromptOpen || Time.timeScale <= 0f) return;
            if (phase == DropPhase.InPlane) Eject();
            else if (phase == DropPhase.Freefall)
            {
                canopyRequested = true;
                OpenCanopy();
            }
        }

        private void Eject()
        {
            if (phase != DropPhase.InPlane || !planeReady) return;
            AarisMobileStreamingFrameGate.ProtectInteraction(AarisMobileStreamingFrameGate.FrameActivity.Drop, 2);
            phase = DropPhase.Freefall;
            transform.position = FlightPosition - Vector3.up * 7f;
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            ShowPlayer();
            ApplyLegacyFallbackPose(false);
            capsule.stepOffset = 0f;
            capsule.enabled = true;
            downwardSpeed = -3f;
            // Preserve some aircraft momentum for a smooth, controllable exit.
            horizontalVelocity = planeFlightDirection *
                Mathf.Min(freefallForwardSpeed, planeSpeed * 0.55f);
            airborneSince = Time.time;
            if (hud != null)
            {
                hud.ShowAerialMovement();
                hud.SetAction("OPEN", true);
            }
            // AdvanceDepartingAircraft handles the short-lived flyaway.
        }

        private void OpenCanopy()
        {
            if (phase != DropPhase.Freefall || Time.time - airborneSince < 0.35f) return;
            AarisMobileStreamingFrameGate.ProtectInteraction(AarisMobileStreamingFrameGate.FrameActivity.Drop, 3);
            canopyRequested = false;
            phase = DropPhase.Opening;
            openingProgress = 0f;
            canopyOpenedAt = Time.time;
            // Early manual deployment must never wait for an optional slot.
            canopy = preparedCanopy;
            preparedCanopy = null;
            if (canopy == null) canopy = AarisOfflineDropVisuals.CreateElongatedCanopy(transform);
            SetCanopyOpeningScale(InitialCanopyScale);
            if (!canopy.activeSelf) canopy.SetActive(true);
            ApplyLegacyFallbackPose(true);
            if (hud != null) hud.SetAction("OPEN", false);
        }

        private void SetCanopyOpeningScale(float scale)
        {
            if (canopy == null) return;
            // CreateElongatedCanopy pivots at the harness. Inflate across
            // the span and chord while preserving the vertical line length.
            // Lifting the pivot to compensate for uniform scaling detached
            // the cords by up to 1.96 m at the start of deployment.
            float s = Mathf.Clamp(scale, InitialCanopyScale, 1f);
            canopy.transform.localScale = new Vector3(s, 1f, s);
        }

        private void Land()
        {
            if (phase == DropPhase.Landing || phase == DropPhase.Landed) return;
            AarisMobileStreamingFrameGate.ProtectInteraction(AarisMobileStreamingFrameGate.FrameActivity.Drop, 2);
            phase = DropPhase.Landing;
            if (canopy != null)
            {
                canopy.transform.SetParent(null, true);
#if UNITY_ANDROID && !UNITY_EDITOR
                landedCanopy = canopy;
                retireCanopyAt = Time.time + 1.25f;
#else
                Destroy(canopy, 1.25f);
#endif
                canopy = null;
            }
            // Eject already restored the renderers. Replaying the aircraft
            // snapshot here can briefly enable legacy pieces and overwrite
            // later visibility changes while the ground HUD is coming back.
            if (footMotor != null) footMotor.RestoreLegacyAerialPose();
            capsule.enabled = true;
            RestoreFootControls();
            phase = DropPhase.Landed;
            Debug.Log("Aaris offline drop: parachute touchdown; on-foot controls restored.");
        }

        private void ApplyLegacyFallbackPose(bool underCanopy)
        {
            // Native Android builds may lack a valid optional imported Avatar.
            // Preserve their animated locomotion if present, and pose only the
            // saved lightweight placeholder if the real Humanoid failed to load.
            if (footMotor != null && (characterVisual == null || !characterVisual.HasWorkingHumanoid))
                footMotor.SetLegacyAerialPose(underCanopy);
        }

        private void HidePlayer()
        {
            if (characterVisual != null) characterVisual.SetPresentationPaused(true);
            if (initialPlayerRenderers == null) return;
            for (int i = 0; i < initialPlayerRenderers.Length; i++)
                if (initialPlayerRenderers[i] != null) initialPlayerRenderers[i].enabled = false;
        }

        private void ShowPlayer()
        {
            // Restore the flight snapshot first. An imported character may
            // have hidden legacy placeholder pieces AFTER this was captured;
            // releasing the rig last reasserts that exclusive visual owner.
            if (initialPlayerRenderers != null)
                for (int i = 0; i < initialPlayerRenderers.Length; i++)
                    if (initialPlayerRenderers[i] != null)
                        initialPlayerRenderers[i].enabled = previousRendererStates[i];
            if (characterVisual == null) characterVisual = GetComponent<AarisCharacterVisual>();
            if (characterVisual != null) characterVisual.SetPresentationPaused(false);
        }

        private void GetPlaneCameraPose(out Vector3 position,
            out Vector3 focus)
        {
            // Preserve a continuous touch offset across ejection without
            // dragging the high aircraft mount into the skydiver view.
            float aircraftPitch = pitch + 20f;
            Vector3 orbit = Quaternion.Euler(-aircraftPitch, yaw, 0f) * Vector3.back;
            // Route-yaw shoulder offset gives the default rear view visible
            // wing/nacelle depth without changing the yaw used by ejection.
            Vector3 shoulder = Quaternion.Euler(0f, yaw, 0f) * Vector3.right;
            Vector3 aircraftPosition = FlightPosition;
            position = aircraftPosition + orbit * 25.5f +
                Vector3.up * 13.5f + shoulder * 3.8f;
            // Look slightly above/forward of the model origin; the saved mesh
            // has a raised tail and engines, so exact-origin focus reads flat.
            focus = aircraftPosition + planeFlightDirection * 2.8f +
                Vector3.up * 0.8f;
        }

        private Vector3 CameraSafePosition(Vector3 focus, Vector3 goal)
        {
            Vector3 delta = goal - focus;
            float distance = delta.magnitude;
            if (distance <= 0.0001f) return goal;
            Vector3 direction = delta / distance;
            // Test the clearance as well as the endpoint. A ledge just past
            // the smoothed camera would otherwise be missed until the next step.
            const float wallGap = 0.2f;
            int n = AarisPhysicsHitBuffer.SphereCast(new Ray(focus, direction),
                0.17f, distance + wallGap, Physics.DefaultRaycastLayers, ref cameraHits, 256,
                out RaycastHit[] hits);
            float allowed = distance;
            for (int i = 0; i < n; i++)
            {
                var hit = hits[i];
                // Only a shorter safe arm can affect the camera. Resolve
                // the collider and its hierarchy only for those candidates.
                float candidate = Mathf.Max(0f, hit.distance - wallGap);
                if (candidate >= allowed) continue;
                Collider obstacle = hit.collider;
                if (obstacle == null) continue;
                Transform contact = obstacle.transform;
                if (contact.IsChildOf(transform) ||
                    (plane != null && contact.IsChildOf(plane.transform))) continue;
                allowed = candidate;
                if (allowed == 0f) break;
            }
            return focus + direction * allowed;
        }

        // Apply the same terrain-relative height convention as touchdown.
        private Vector3 ClampCameraAboveTerrain(Vector3 point)
        {
            var tiles = flightTerrains;
            if (tiles == null) return point;
            foreach (var surface in tiles)
            {
                if (!surface.Contains(point.x, point.z)) continue;
                Terrain tile = surface.terrain;
                TerrainData data = tile != null ? tile.terrainData : null;
                if (data == null) continue;
                Vector3 origin = surface.origin;
                float minimumY = origin.y + tile.SampleHeight(point) + 0.8f;
                if (minimumY <= point.y) continue;
                // A height sample exists even inside a terrain opening.
                // Only ask about holes when that sample would lift the camera.
                float u = Mathf.Clamp01((point.x - origin.x) / surface.size.x);
                float v = Mathf.Clamp01((point.z - origin.z) / surface.size.z);
                // Overlapping terrain tiles can differ at their edges.
                // Clamp to the highest actual surface rather than trusting
                // whichever tile happens to be enumerated first.
                if (!IsTerrainHole(data, u, v)) point.y = minimumY;
            }
            return point;
        }

        private void LateUpdate()
        {
            if (!planeReady || view == null || phase == DropPhase.Landed) return;
            Vector3 pos, focus, orbitChange = Vector3.zero;
            if (phase == DropPhase.InPlane)
            {
                // Keep the camera independent from the tiny visual airframe
                // gusts, but frame the aircraft from a higher three-quarter
                // angle so wing volume/nacelles read as a full-size transport.
                GetPlaneCameraPose(out pos, out focus);
            }
            else
            {
                Vector3 behind = Quaternion.Euler(-pitch, yaw, 0f) * Vector3.back;
                // Keep the diver near centre until the unfolding canopy
                // needs headroom. Blend the arm and pivot together so the
                // opening frame does not jump by a metre.
                float spread = phase == DropPhase.Freefall ? 0f :
                    phase == DropPhase.Opening ? Mathf.SmoothStep(0f, 1f, openingProgress) : 1f;
                float radius = Mathf.Lerp(9.5f, 8.5f, spread);
                if (dragPitch != 0f)
                    orbitChange = (behind - Quaternion.Euler(dragPitch - pitch, yaw, 0f) * Vector3.back) * radius;
                pos = transform.position + behind * radius
                    + Vector3.up * Mathf.Lerp(3.2f, 4.6f, spread);
                focus = transform.position + Vector3.up * Mathf.Lerp(1.55f, 2.8f, spread);
            }
            // Speed reads through the lens; gameplay steering and the capsule
            // stay independent. The short canopy impulse is critically bounded
            // and applied before the existing wall/terrain camera sweeps.
            float fallBlend = phase == DropPhase.Freefall
                ? Mathf.InverseLerp(6f, freefallFastSink, Mathf.Abs(downwardSpeed)) : 0f;
            float openingAge = Mathf.Max(0f, Time.time - canopyOpenedAt);
            float openingKick = phase == DropPhase.Opening || phase == DropPhase.Gliding
                ? Mathf.Sin(Mathf.Min(1f, openingAge / .55f) * Mathf.PI) *
                    Mathf.Clamp01(1f - openingAge / .55f) : 0f;
            pos += Vector3.up * (openingKick * .42f);
            focus += Vector3.down * (openingKick * .14f);
            float fovTarget = flightBaseFov + fallBlend * 9f - openingKick * 2.5f;
            if (Mathf.Abs(view.fieldOfView - fovTarget) > .01f)
                view.fieldOfView = Mathf.Lerp(view.fieldOfView, fovTarget,
                    1f - Mathf.Exp(-6f * Time.deltaTime));
            // The aircraft flies hundreds of metres above the highest saved
            // terrain point; its own collider is excluded from this sweep.
            // Skip the two unnecessary per-frame physics casts in plane mode.
            Vector3 requestedArm = pos - focus;
            if (phase != DropPhase.InPlane) pos = CameraSafePosition(focus, pos);
            // Carry the current camera with its subject before easing the
            // orbit. Damping world-space travel made the framing pump when
            // long frames alternated with short ones, even in a steady glide.
            // Move from the distant aircraft view to the player without
            // spending the largest fraction of the transition on EJECT.
            // Only ease the framing. Carry every metre the capsule moved.
            float orbitSeconds = Time.deltaTime;
            if (phase == DropPhase.Freefall && Time.time - airborneSince < .32f)
            {
                float age = Mathf.Max(0f, Time.time - airborneSince);
                orbitSeconds = Mathf.Min(.05f, orbitSeconds) * Mathf.Lerp(.15f, 1f, age / .32f);
            }
            // Move around the subject, not across the chord. A half-turn
            // previously drove the camera through the aircraft, then applied
            // a second delay to the look direction. Keep positional easing
            // for ejection, canopy motion and obstacle recovery only.
            Vector3 carried = view.transform.position + cameraTravel;
            Quaternion turn = Quaternion.identity;
            if ((dragYaw != 0f || dragPitch != 0f) && phase != DropPhase.InPlane)
            {
                turn = Quaternion.Euler(0f, dragYaw, 0f);
                if (dragPitch != 0f)
                {
                    // The fall and canopy pivots differ from the look point.
                    // Rotate by the change in actual viewing angle at that
                    // pivot. Applying raw pitch here would overshoot a glide.
                    // Use unoccluded arms so a wall cannot change sensitivity.
                    Vector3 beforeArm = requestedArm - orbitChange;
                    turn = Quaternion.FromToRotation(beforeArm, requestedArm) * turn;
                }
                carried = focus + turn * (carried - focus);
            }
            dragYaw = dragPitch = 0f;
            Vector3 next = phase == DropPhase.InPlane ? pos :
                Vector3.Lerp(carried, pos, 1f - Mathf.Exp(-7f * orbitSeconds));
            cameraTravel = Vector3.zero;
            // At 800 m the 60 Hz lerp can round back to the same float
            // every frame with 0.244 mm left. Finish on the exact endpoint
            // swept above, never on an unchecked intermediate position.
            const float settleDistance = 0.0005f;
            if (phase != DropPhase.InPlane && orbitSeconds > 0f &&
                (next - pos).sqrMagnitude <= settleDistance * settleDistance)
                next = pos;
            // A distinct step can still cross a wall. Preserve the original
            // clearance test even when the orbit is paused.
            else if (phase != DropPhase.InPlane &&
                (next - pos).sqrMagnitude > 0.00000001f)
                next = CameraSafePosition(focus, next);
            // Near a mountain, a collision sweep alone may start below the
            // native Terrain surface. Check only the active tile on descent.
            if (phase != DropPhase.InPlane)
                next = ClampCameraAboveTerrain(next);
            view.transform.position = next;
            Vector3 lookDirection = focus - next;
            if (lookDirection.sqrMagnitude > 0.00000001f)
            {
                Quaternion aim = Quaternion.LookRotation(lookDirection, Vector3.up);
                if (phase == DropPhase.InPlane)
                {
                    view.transform.rotation = aim;
                    return;
                }
                Quaternion carriedAim = turn * view.transform.rotation;
                // A diagonal drag during ejection can rotate the old
                // shoulder offset about a different axis. Keep a level horizon.
                if (orbitChange.sqrMagnitude > 0f && Mathf.Abs((carriedAim * Vector3.right).y) > .0001f)
                    carriedAim = Quaternion.LookRotation(carriedAim * Vector3.forward, Vector3.up);
                view.transform.rotation = Quaternion.Slerp(carriedAim, aim, 1f - Mathf.Exp(-9f * Time.deltaTime));
            }
        }

        private void RestoreFootControls()
        {
            exitPromptOpen = false;
            // An aborted flight or a freefall landing may never have opened it.
            if (preparedCanopy != null) { Destroy(preparedCanopy); preparedCanopy = null; }
            // Disabling the flight HUD clears its stick. Capture only a live
            // steering contact before that happens, never on an aborted drop.
            Touch steering = default;
            Vector2 offset = default;
            bool carryMove = phase == DropPhase.Landing && hud != null &&
                hud.TryGetLandingMove(out steering, out offset) && steering.fingerId != lookFinger;
            controlsSuspended = false;
            canopyOpenedAt = -10f;
            // The foot motor resumes its own FOV authority at touchdown.
            if (view != null && flightBaseFov > 0f) view.fieldOfView = flightBaseFov;
            if (hud != null)
            {
                hud.gameObject.SetActive(false);
                Destroy(hud.gameObject);
                hud = null;
            }
            if (combat != null) combat.enabled = combatWasEnabled;
            if (battleCanvas != null) battleCanvas.enabled = battleCanvasWasEnabled;
            if (weaponCanvas != null) weaponCanvas.enabled = weaponCanvasWasEnabled;
            if (battleRaycaster != null) battleRaycaster.enabled = battleRaycasterWasEnabled;
            if (weaponRaycaster != null) weaponRaycaster.enabled = weaponRaycasterWasEnabled;
            if (footMotor != null)
            {
                // Aerial orbit uses -pitch; the grounded orbit uses +pitch.
                // Convert the sign once to keep the same look direction.
                footMotor.PrepareAerialCameraHandoff(yaw, -pitch);
                float impactSpeed = phase == DropPhase.Landing
                    ? Mathf.Max(0f, -downwardSpeed) : 0f;
                footMotor.ResumeFromAerialDrop(impactSpeed);
                // Landed skips flight LateUpdate. Carry the last unread turn
                // even if the look finger lifted on this contact frame.
                // Recovery and abort already snapped directly to the target.
                if (impactSpeed > 0f)
                    footMotor.CarryLandingSwipe(dragYaw, dragPitch - pitch);
                dragYaw = dragPitch = 0f;
                if (carryMove) footMotor.ContinueAerialMove(steering, offset);
                // The next sample of a held swipe will be Moved, not Began.
                // Aborting the drop restores controls without inheriting input.
                if (phase == DropPhase.Landing && lookFinger >= 0)
                    footMotor.ContinueAerialLook(lookFinger, lastLookPosition);
                footMotor.enabled = true;
            }
            lookFinger = -1;
        }

        internal void StopForResult()
        {
            if (HasLanded || !isActiveAndEnabled) return;
            // A failed setup or a result can arrive during boarding. Do not
            // let the pending rig/plane work put a new HUD over the result.
            StopAllCoroutines();
            if (hud != null) hud.gameObject.SetActive(false);
            lookFinger = -1;
            controlsSuspended = false; // This is not an abort back to the walking spawn.
            enabled = false;
        }

        private void OnDisable()
        {
            EndBoarding();
            RetireAircraft();
#if UNITY_ANDROID && !UNITY_EDITOR
            RetireLandedCanopy();
#endif
            if (!controlsSuspended) return;
            if (canopy != null) { Destroy(canopy); canopy = null; }
            // An interrupted drop must not register an airborne location as
            // the foot motor's HOME point. Abort to the known ground spawn
            // before handing ownership back, even if the component re-enables.
            if (capsule != null) capsule.enabled = false;
            transform.SetPositionAndRotation(preFlightGroundPosition, cachedPlayerRotation);
            if (capsule != null) capsule.enabled = true;
            phase = DropPhase.Landed;
            ShowPlayer();
            if (footMotor != null) footMotor.RestoreLegacyAerialPose();
            RestoreFootControls();
        }
    }

    /// <summary>Dedicated portrait/landscape-safe touch HUD; no 1920x1080 hard-coded overlay.</summary>
    public sealed class AarisOfflineDropHud : MonoBehaviour
    {
        private AarisOfflineDrop owner;
        private Canvas canvas;
        private RectTransform safe;
        private Button ejectAction, openAction;
        private RectTransform actionHitRect, stickHitRect;
        private Text actionLabel, altitude, flightStatus, actionAltitude;
        private Rect previousSafeArea;
        private Vector2Int previousScreen;
        private float nextTelemetry;
        private bool hasTelemetry;
        private int lastAltitudeMetres, lastSpeedKmh;
        private AarisOfflineDrop.DropPhase lastTelemetryPhase;
        private float nextSafeAreaPollAt;
        private AarisOfflineDropStick stick;
        public Vector2 MoveInput => stick != null ? stick.Value : Vector2.zero;
        internal int MoveFingerId => stick != null ? stick.MoveFingerId : -1;
        internal bool TelemetryDue => Time.unscaledTime >= nextTelemetry;

        internal bool TryGetLandingMove(out Touch steering, out Vector2 offset)
        {
            steering = default;
            offset = default;
            int id = MoveFingerId;
            if (id < 0 || EventSystem.current == null ||
                !(EventSystem.current.currentInputModule is StandaloneInputModule)) return false;
            int count = Input.touchCount;
            for (int i = 0; i < count; i++)
            {
                Touch sample = AarisHudButton.FrameTouch(i);
                if (sample.fingerId != id) continue;
                steering = sample;
                return stick.TryLandingOffset(sample, out offset);
            }
            return false;
        }

        // Direct screen-space ownership check on TouchPhase.Began, independent
        // of EventSystem.Update order. ScreenSpaceOverlay uses a null camera.
        internal bool CapturesScreenPosition(Vector2 screenPosition) =>
            (actionHitRect != null && actionHitRect.gameObject.activeInHierarchy &&
             RectTransformUtility.RectangleContainsScreenPoint(
                 actionHitRect, screenPosition, null)) ||
            (stickHitRect != null && stickHitRect.gameObject.activeInHierarchy &&
             RectTransformUtility.RectangleContainsScreenPoint(
                 stickHitRect, screenPosition, null));

        public static AarisOfflineDropHud Create(AarisOfflineDrop owner)
        {
            var hud = new GameObject("Aaris Offline Drop HUD", typeof(AarisOfflineDropHud))
                .GetComponent<AarisOfflineDropHud>();
            hud.Initialize(owner);
            return hud;
        }

        private void Initialize(AarisOfflineDrop value)
        {
            owner = value;
            if (FindFirstObjectByType<EventSystem>() == null)
            {
                var eventRoot = new GameObject("Aaris Drop EventSystem", typeof(EventSystem),
                    typeof(StandaloneInputModule));
            }
            var root = new GameObject("Drop Canvas", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            root.transform.SetParent(transform, false);
            canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 270;
            var scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.matchWidthOrHeight = 0.5f;
            safe = new GameObject("Safe Area", typeof(RectTransform)).GetComponent<RectTransform>();
            safe.SetParent(root.transform, false);
            safe.offsetMin = safe.offsetMax = Vector2.zero;
            ApplySafeArea();

            var buttonRoot = new GameObject("Action", typeof(RectTransform), typeof(Image));
            buttonRoot.transform.SetParent(safe, false);
            RectTransform buttonRect = buttonRoot.GetComponent<RectTransform>();
            actionHitRect = buttonRect;
            buttonRect.anchorMin = buttonRect.anchorMax = new Vector2(0.84f, 0.55f);
            buttonRect.sizeDelta = new Vector2(110f, 110f);
            var actionImage = buttonRoot.GetComponent<Image>();
            actionImage.sprite = AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Control);
            actionImage.color = AarisMobileHudStyle.Warm;
            var direction = AarisMobileHudStyle.Symbol(buttonRoot.transform, AarisHudGlyphs.VehicleChevrons,
                new Vector2(0f, -17f), Vector2.one * 30f, new Color(1f, .76f, .28f));
            direction.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 180f);
            // Share the art, but not the press target. A finger held across
            // automatic ejection (or another thumb's tap) must never queue OPEN.
            actionImage.raycastTarget = false;
            ejectAction = BindAction(actionImage, AarisOfflineDrop.DropPhase.InPlane);
            openAction = BindAction(actionImage, AarisOfflineDrop.DropPhase.Freefall);
            actionLabel = Label(buttonRoot.transform, "EJECT", 20, TextAnchor.MiddleCenter);
            actionLabel.fontStyle = FontStyle.Bold;
            actionLabel.rectTransform.sizeDelta = new Vector2(96f, 30f);
            actionLabel.rectTransform.anchoredPosition = new Vector2(0f, 11f);

            var altitudeRoot = new GameObject("Flight Telemetry", typeof(RectTransform), typeof(Image));
            altitudeRoot.transform.SetParent(safe, false);
            var altRect = altitudeRoot.GetComponent<RectTransform>();
            altRect.anchorMin = altRect.anchorMax = Vector2.one;
            altRect.anchoredPosition = new Vector2(-108f, -60f);
            altRect.sizeDelta = new Vector2(180f, 88f);
            var altitudeBackground = altitudeRoot.GetComponent<Image>();
            altitudeBackground.color = new Color(.025f, .055f, .09f, .87f);
            altitudeBackground.raycastTarget = false;
            var amber = new Color(1f, .76f, .30f);
            AarisMobileHudStyle.Graphic(altRect, "Flight stripe", Vector2.one * .5f,
                new Vector2(-88f, 0f), new Vector2(4f, 88f), null, amber);
            flightStatus = Label(altRect, "ON BOARD", 15, TextAnchor.MiddleLeft);
            flightStatus.fontStyle = FontStyle.Bold;
            flightStatus.color = amber;
            flightStatus.rectTransform.sizeDelta = new Vector2(148f, 24f);
            flightStatus.rectTransform.anchoredPosition = new Vector2(0f, 24f);
            altitude = Label(altRect, "ALT  -- m\nSPD  -- km/h", 17, TextAnchor.MiddleLeft);
            Stretch(altitude.rectTransform);
            altitude.rectTransform.offsetMin = new Vector2(16f, 6f);
            altitude.rectTransform.offsetMax = new Vector2(-8f, -29f);
            if (!AarisMobileHudStyle.DetailedHud)
            {
                altitudeRoot.SetActive(false);
                direction.rectTransform.sizeDelta = Vector2.one * 22f;
                direction.rectTransform.anchoredPosition = new Vector2(0f, -9f);
                actionAltitude = AarisMobileHudStyle.Number(buttonRoot.transform, "Altitude",
                    new Vector2(0f, -30f), new Vector2(64f, 15f), 11);
                actionAltitude.color = amber;
            }

            var baseStick = new GameObject("Skydiving Stick", typeof(RectTransform),
                typeof(Image), typeof(AarisOfflineDropStick));
            baseStick.transform.SetParent(safe, false);
            var rect = baseStick.GetComponent<RectTransform>();
            stickHitRect = rect;
            rect.anchorMin = rect.anchorMax = Vector2.zero;
            rect.anchoredPosition = new Vector2(100f, 102f);
            rect.sizeDelta = new Vector2(152f, 152f);
            baseStick.GetComponent<Image>().sprite = AarisHudGlyphs.Ring;
            stick = baseStick.GetComponent<AarisOfflineDropStick>();
            stick.Build();
            baseStick.SetActive(false);
            AarisHudGlyphs.ApplyCanvasShader(root.transform);
        }

        private Button BindAction(Image face, AarisOfflineDrop.DropPhase phase)
        {
            var hit = AarisMobileHudStyle.Graphic(face.transform,
                phase == AarisOfflineDrop.DropPhase.InPlane ? "Eject" : "Open parachute",
                Vector2.zero, Vector2.zero, Vector2.zero, null, Color.clear);
            Stretch(hit.rectTransform);
            hit.raycastTarget = true;
            var button = AarisMobileHudStyle.BindButton(hit, () =>
            {
                if (owner != null && owner.isActiveAndEnabled && owner.Phase == phase)
                    owner.OnAction();
            });
            button.targetGraphic = face;
            return button;
        }

        private void ApplySafeArea()
        {
            Rect area = Screen.safeArea;
            var screen = new Vector2Int(Screen.width, Screen.height);
            if (screen.x <= 0 || screen.y <= 0 ||
                (previousScreen == screen && previousSafeArea == area)) return;
            previousScreen = screen;
            previousSafeArea = area;
            safe.anchorMin = new Vector2(area.xMin / Screen.width, area.yMin / Screen.height);
            safe.anchorMax = new Vector2(area.xMax / Screen.width, area.yMax / Screen.height);
            safe.offsetMin = safe.offsetMax = Vector2.zero;
        }

        // Orientation/size changes update immediately. Inset-only changes (system bars)
        // still refresh periodically without a native safeArea query every frame.
        private void Update()
        {
            if (safe == null) return;
            if (previousScreen.x != Screen.width ||
                previousScreen.y != Screen.height ||
                Time.unscaledTime >= nextSafeAreaPollAt)
            {
                nextSafeAreaPollAt = Time.unscaledTime + 0.4f;
                ApplySafeArea();
            }
        }
        public void SetAction(string label, bool visible)
        {
            bool inPlane = owner != null && owner.Phase == AarisOfflineDrop.DropPhase.InPlane;
            ejectAction.gameObject.SetActive(visible && inPlane);
            openAction.gameObject.SetActive(visible && !inPlane);
            actionHitRect.gameObject.SetActive(visible);
            if (actionLabel != null) actionLabel.text = label;
        }
        internal void ShowAerialMovement() => stick.gameObject.SetActive(true);

        public void SetTelemetry(float metres, float kmph, AarisOfflineDrop.DropPhase phase)
        {
            if (altitude == null || !TelemetryDue) return;
            nextTelemetry = Time.unscaledTime + 0.15f;
            int altitudeMetres = Mathf.CeilToInt(metres);
            int speedKmh = Mathf.RoundToInt(kmph);
            if (hasTelemetry && lastAltitudeMetres == altitudeMetres &&
                lastSpeedKmh == speedKmh && lastTelemetryPhase == phase) return;
            hasTelemetry = true;
            lastAltitudeMetres = altitudeMetres;
            lastSpeedKmh = speedKmh;
            lastTelemetryPhase = phase;
            if (actionAltitude != null)
            {
                if (actionHitRect.gameObject.activeSelf)
                    actionAltitude.text = altitudeMetres + " m";
                return;
            }
            string phaseLabel = phase switch
            {
                AarisOfflineDrop.DropPhase.InPlane => "ON BOARD",
                AarisOfflineDrop.DropPhase.Freefall => "FREEFALL",
                AarisOfflineDrop.DropPhase.Opening => "DEPLOYING",
                AarisOfflineDrop.DropPhase.Gliding => "PARACHUTE",
                AarisOfflineDrop.DropPhase.Landing => "LANDING",
                _ => "LANDED"
            };
            if (flightStatus.text != phaseLabel) flightStatus.text = phaseLabel;
            altitude.text = "ALT   " + altitudeMetres + " m\nSPD   " + speedKmh + " km/h";
        }
        private static Text Label(Transform parent, string value, int fontSize, TextAnchor align)
        {
            var textObject = new GameObject("Label", typeof(RectTransform), typeof(Text));
            textObject.transform.SetParent(parent, false);
            var text = textObject.GetComponent<Text>();
            text.text = value;
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = fontSize;
            text.alignment = align;
            text.color = Color.white;
            text.raycastTarget = false;
            return text;
        }
        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }
    }

    public sealed class AarisOfflineDropStick : MonoBehaviour,
        IPointerDownHandler, IDragHandler, IPointerUpHandler, ICancelHandler, IInitializePotentialDragHandler
    {
        private RectTransform area, knob;
        private Vector2 stickOrigin;
        private int finger = int.MinValue;
        private int pressFrame;
        public Vector2 Value { get; private set; }
        internal int MoveFingerId => finger;

        internal bool TryLandingOffset(Touch sample, out Vector2 offset)
        {
            offset = default;
            if (finger < 0 || sample.fingerId != finger || area == null ||
                !AarisHudButton.ContinuesPress(sample.phase, pressFrame, Time.frameCount) ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    area, sample.position, null, out Vector2 local)) return false;
            // Transfer raw travel from the rebased origin. Value already
            // contains the dead zone and would filter a fine push twice.
            offset = local - stickOrigin;
            return true;
        }

        public void Build()
        {
            area = GetComponent<RectTransform>();
            var child = new GameObject("Knob", typeof(RectTransform), typeof(Image));
            child.transform.SetParent(area, false);
            knob = child.GetComponent<RectTransform>();
            knob.sizeDelta = new Vector2(57f, 57f);
            var image = knob.GetComponent<Image>();
            image.sprite = AarisHudGlyphs.Knob;
            image.raycastTarget = false;
        }
        public void OnPointerDown(PointerEventData data)
        {
            // Only one actual left-button/touch pointer may steer the canopy.
            if (data == null || data.button != PointerEventData.InputButton.Left ||
                (finger != int.MinValue && (finger != data.pointerId || pressFrame == Time.frameCount))) return;
            if (area == null || !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                area, data.position, data.pressEventCamera, out stickOrigin)) return;
            finger = data.pointerId;
            pressFrame = Time.frameCount;
            Value = Vector2.zero;
            if (knob != null) knob.anchoredPosition = Vector2.zero;
        }
        public void OnInitializePotentialDrag(PointerEventData data)
        {
            // FloatingStick already filters resting thumb drift in local
            // units. A second, pixel-based threshold loses small corrections.
            if (data != null && finger != int.MinValue && data.pointerId == finger)
                data.useDragThreshold = false;
        }
        public void OnDrag(PointerEventData data)
        {
            if (data == null || finger != data.pointerId || area == null) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                area, data.position, data.pressEventCamera, out Vector2 local)) return;
            Value = AarisThirdPersonPlayer.FloatingStick(local, ref stickOrigin);
            if (knob != null) knob.anchoredPosition = Value * 44f;
        }
        public void OnPointerUp(PointerEventData data)
        {
            if (data != null && finger == data.pointerId) ResetStick();
        }

        // Android occasionally drops PointerUp/Cancel on a system gesture or
        // touch snapshot loss, without pausing the app. A stuck parachute
        // stick would otherwise keep steering indefinitely. Reconcile after
        // StandaloneInputModule.Update; no work or allocation when idle.
        private void LateUpdate()
        {
            if (finger == int.MinValue) return;
            EventSystem system = EventSystem.current;
            if (system == null || system.currentInputModule == null)
            {
                ResetStick();
                return;
            }
            if (!(system.currentInputModule is StandaloneInputModule)) return;
            if (!AarisHudButton.IsPointerPhysicallyHeld(finger, pressFrame)) ResetStick();
        }

        public void OnCancel(BaseEventData data) => ResetStick();

        private void ResetStick()
        {
            finger = int.MinValue;
            Value = Vector2.zero;
            if (knob != null) knob.anchoredPosition = Vector2.zero;
        }
        private void OnDisable() => ResetStick();
        private void OnApplicationPause(bool paused) { if (paused) ResetStick(); }
        private void OnApplicationFocus(bool focused) { if (!focused) ResetStick(); }
    }
}
