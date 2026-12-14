#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        // The runner sets this process environment before Editor startup.
        // Native scene/domain reloads retain that same immutable run mode.
        private static readonly bool PresentationOnly =
            Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_RENDERING") == "isolated";
        private static bool presentationBoarding, presentationFreefall, presentationCanopy;
        private static int presentationSupplyStage, presentationScheduleAttempts, presentationBlockedStage;
        private static float presentationNextSchedule, presentationSupplyStarted, presentationBlockStarted;
        private static Material presentationFloorPaint;
        private static GameObject presentationBlock;
        private static readonly List<PresentationPhoto> presentationPhotos = new List<PresentationPhoto>();

        [Serializable] private sealed class PresentationPhoto
        {
            public string file, sourceObject, sourceObject2;
            public string readback = "Enabled native camera, production-matched MSAA color target, explicit same-format resolve, ordinary endCameraRendering + ReadPixels";
            public Vector3 cameraPosition, cameraTarget, sourcePosition;
            public int width = 1280, height = 720, cameraMask, nativeFrame, foregroundPixels, magentaPixels;
            public int requestedFrame, firstBeginFrame = -1, lastBeginFrame = -1, lastEndFrame = -1,
                completedNativeFrames, readyFromFrame = -1, activeSourceRenderers, sourceRenderersInFrustum,
                colorPassCount, temporarilyHiddenRenderers, restoredRendererCount;
            public float distanceToBoundsCenter, unscaledSeconds, fieldOfView, aspect;
            public double elapsedWallSeconds;
            public bool passed, cameraEnabled, ownsTargetTexture, allColorPassesCompiled,
                anythingCompiling, sourceOnlyVisibilityRestored, resourcesDisposed;
            public string cameraType, rendererType, targetColorFormat, targetDepthFormat,
                readbackFormat, failure, requestedUtc, completedUtc;
            public int targetMsaaSamples, requestedMsaaSamples, supportedMsaaSamples, productionPipelineMsaaSamples,
                productionCameraTargetMsaaSamples, qualityAntiAliasing, resolvedMsaaSamples, depthOnlyAttachmentWarnings;
            public bool productionCameraAllowsMsaa, photoCameraAllowsMsaa, rendererSupportsMsaa,
                productionRendererSupportsMsaa,
                targetBindTextureMs, resolvedBindTextureMs, explicitResolveCompleted,
                effectiveDepthPrimingObserved, effectiveDepthPriming;
            public bool resolvedCreatedBeforeEnsure, resolvedCreateAttempted, resolvedCreateReturned,
                resolvedCreatedAfterEnsure, resolvedCreatedBeforeReadback;
            public int resolvedWidth, resolvedHeight;
            public string productionPipeline, productionRendererType, activeBuildTarget, resolvedColorFormat, resolvedDepthFormat,
                rendererRenderingMode, lastDepthOnlyAttachmentWarning;
            public Rect cameraRect, pixelRect;
            public Matrix4x4 worldToCameraMatrix, projectionMatrix;
            public Color32 actualClearPixel;
            public PresentationSourceRenderer[] sourceRenderers;
        }
        [Serializable] private sealed class PresentationSourceRenderer
        {
            public string name, hierarchyPath;
            public int layer;
            public bool enabled, forceRenderingOff, activeInHierarchy, isVisible, intersectsPhotoFrustum;
            public Vector3 boundsCenter, boundsSize, viewportCenter;
            public string[] materialShaders;
            public ShaderPassObservation[] materialPasses;
        }
        private sealed class PendingPresentationPhoto
        {
            public GameObject source, other, cameraObject;
            public Camera camera;
            public RenderTexture target, resolved;
            public PresentationPhoto evidence;
            public string path;
            public float fixedDistance;
            public double started;
            public int lastCountedEndFrame = -1;
            public bool borrowedVisibility, completed;
            public Exception error;
            public readonly List<Renderer> hidden = new List<Renderer>();
        }
        private static PendingPresentationPhoto pendingPresentationPhoto;
        [Serializable] private sealed class PresentationPhotoReport
        {
            public string result, unity, sourceCommit;
            public string scope = "Actual production supply objects and shaders, photographed in native Play Mode. " +
                "Only player/tactical visual layers are rasterized; original world colliders and simulation remain. " +
                "The 400m image is isolated visibility against the QA background, not terrain-occlusion or handset proof. " +
                "No frame/GC/CPU performance measurements are produced by this presentation mode.";
            public List<PresentationPhoto> photos;
        }

        private static void InstallPresentationHooks()
        {
            if (!PresentationOnly) return;
            AarisNativePresentationIsolation.BeforeGameCameraRender -= RefreshPresentationVisuals;
            AarisNativePresentationIsolation.BeforeGameCameraRender += RefreshPresentationVisuals;
        }

        private static void InitializePresentationReport()
        {
            if (!PresentationOnly) return;
            Require(!HeadlessSimulation && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null,
                "ISOLATED_PRESENTATION_REQUIRES_ACTUAL_GRAPHICS");
            report.presentationOnly = true;
            report.renderingScope = "PRESENTATION_ONLY: real native 1280x720 GameView with original overlay HUDs; " +
                "camera culling restricted to player layer8 and QA renderer-only visuals on verified unused TransparentFX layer1. " +
                "World/terrain rasterization, camera shadows and postprocessing excluded. " +
                "Separate headless evidence owns the 100-rival simulation/CPU measurements.";
            report.scope = "Short actual production scene/physics presentation run. Real plane/freefall/canopy/landing, " +
                "tactical HUD events, preview geometry, normal scheduled airdrop movement and both production result screens. " +
                "Fixture gun, native support floor and one blocked-placement collider are explicit QA setup. " +
                "No source scene, camera asset, material asset, layer table or physics collision matrix is saved. " +
                "Supply photo targets use explicit ARGB32 color, the observed production camera/pipeline MSAA count and HDRoff. " +
                "A separate same-format single-sample target receives an explicit resolve before RGBA32 readback. " +
                "Requested, supported and created samples plus the native renderer depth-priming state are recorded; " +
                "this owned-target diagnostic is not a claim of full GameView or handset equivalence. " +
                "After Editor exit, the runner separately reports any exact reviewed temporary QualitySettings normalization, " +
                "retains its raw preimage/postimage/diff, and verifies exact original bytes restored in the disposable export. " +
                "Raw source/settings immutability is never inferred from that restoration.";
            report.workload = "Presentation only; no profile warmup/sample phases, no frame-time/GC distributions. " +
                "Runtime Error, Exception and Assert messages remain fatal. " +
                "One production result-button restart is used to obtain the distinct elimination screen.";
            report.measurementSources = "No frame/CPU/GC performance measurements in isolated presentation mode. " +
                "Actual camera readbacks, production HUD layout rectangles and functional native assertions only.";
            AarisNativePresentationIsolation.AssertReservedLayerUnused(SceneManager.GetActiveScene());
        }

        private static void IncludePresentationField(Component owner, string field)
        {
            if (owner == null) return;
            object value = Read(owner, field);
            GameObject item = value as GameObject;
            if (item == null && value is Component component) item = component.gameObject;
            if (item != null) AarisNativePresentationIsolation.IncludeVisualHierarchy(item);
        }

        private static void RefreshPresentationVisuals()
        {
            if (!PresentationOnly || finishing) return;
            IncludePresentationField(drop, "plane"); IncludePresentationField(drop, "canopy");
            IncludePresentationField(supply, "plane"); IncludePresentationField(supply, "crate");
            IncludePresentationField(supply, "canopy"); IncludePresentationField(supply, "smoke");
            IncludePresentationField(trajectory, "arc"); IncludePresentationField(trajectory, "impact");
            IncludePresentationField(gloo, "ghost");
        }

        private static bool PresentationBeforePlaneAction()
        {
            if (!PresentationOnly || CompactHudRequested || presentationBoarding || report.matchesObserved != 0) return false;
            Require(motor.gameObject.layer == 8, "PRESENTATION_PLAYER_LAYER_MISMATCH");
            presentationBoarding = true;
            RefreshPresentationVisuals();
            RequestScreenshot("boarding-aircraft-isolated");
            return true;
        }

        private static bool PresentationDuringFreefall()
        {
            if (!PresentationOnly || CompactHudRequested || presentationFreefall || report.matchesObserved != 1 ||
                Time.time - phaseStarted < .2f) return false;
            presentationFreefall = true;
            Require(drop.IsFreefall, "FREEFALL_PHOTO_HAS_NO_NATIVE_FREEFALL");
            RefreshPresentationVisuals(); RequestScreenshot("freefall-isolated");
            return true;
        }

        private static bool PresentationBeforeLandingSupport()
        {
            if (!PresentationOnly || CompactHudRequested || presentationCanopy || report.matchesObserved != 1) return false;
            presentationCanopy = true;
            Require(drop.IsUnderCanopy && drop.Phase == AarisOfflineDrop.DropPhase.Gliding,
                "CANOPY_PHOTO_HAS_NO_NATIVE_GLIDE");
            RefreshPresentationVisuals(); RequestScreenshot("parachute-isolated");
            return true;
        }

        private static void BeginPresentationSupply()
        {
            BuildMovementFixture();
            motor.SetEditorLocomotionQAInput(Vector2.zero); motor.CancelAutoSprint();
            PlacePlayer(movementOrigin + new Vector3(-10f, .08f, 0f));
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "QA neutral floor visual only";
            floor.transform.SetParent(fixture.transform, true);
            floor.transform.position = movementOrigin + new Vector3(0f, -.5f, 15f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            floor.layer = AarisNativePresentationIsolation.VisualLayer;
            floor.GetComponent<Collider>().enabled = false;
            Object.Destroy(floor.GetComponent<Collider>()); // Existing fixture BoxCollider owns actual support.
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            Require(shader != null && shader.isSupported, "QA_NEUTRAL_FLOOR_SHADER_UNAVAILABLE");
            presentationFloorPaint = new Material(shader) { name = "QA temporary neutral visual floor" };
            presentationFloorPaint.SetColor("_BaseColor", new Color(.21f, .24f, .25f, 1f));
            floor.GetComponent<Renderer>().sharedMaterial = presentationFloorPaint;
            AarisWeaponSpec spec = AarisWeaponCatalog.Get("AssaultRifle");
            Require(spec != null && spec.Valid && inventory.TryPickup(new AarisWeaponState(spec, 0x519B001u), out _),
                "PRESENTATION_AUTHORED_GUN_FIXTURE_NOT_EQUIPPED");
            int magazine = inventory.Current.Magazine, sequence = battle.AttackSequence;
            battle.SetFireHeld(true); battle.SetFireHeld(false);
            Check(inventory.Current.Magazine == magazine - 1 && battle.AttackSequence == sequence + 1,
                "Presentation reload fixture starts from one actual accepted public shot");
            presentationSupplyStarted = Time.time; presentationNextSchedule = 0f;
            presentationSupplyStage = presentationScheduleAttempts = 0;
            phaseStarted = Time.time; phase = 20;
        }

        private static void PresentationSupply()
        {
            if (PollPresentationPhoto()) return;
            Require(Time.time - presentationSupplyStarted < 100f, "PRESENTATION_SUPPLY_EVENT_TIMEOUT");
            RefreshPresentationVisuals();
            if (presentationSupplyStage == 0)
            {
                if (!supply.Prepared || !(bool)Read(director, "CanEngage") || Time.time < presentationNextSchedule) return;
                Require(++presentationScheduleAttempts <= 3, "PRESENTATION_SUPPLY_SITE_NOT_ACCEPTED");
                presentationNextSchedule = Time.time + 1f;
                if (!supply.TryScheduleDrop((float)Read(supply, "nextDropElapsed"))) return;
                Check(supply.Phase == AarisTacticalAirdrop.AirdropPhase.Flyover && supply.DropRevision == 1,
                    "Production airdrop scheduler starts the actual supply aircraft for presentation");
                RefreshPresentationVisuals();
                CapturePresentationPhoto("supply-aircraft-isolated", (GameObject)Read(supply, "plane"));
                presentationSupplyStage = 1;
            }
            else if (presentationSupplyStage == 1)
            {
                if (supply.Phase != AarisTacticalAirdrop.AirdropPhase.Descending) return;
                var crate = (GameObject)Read(supply, "crate");
                var canopy = (GameObject)Read(supply, "canopy");
                Require(crate.activeInHierarchy && canopy.activeInHierarchy, "DESCENDING_CARGO_VISUALS_NOT_ACTIVE");
                CapturePresentationPhoto("supply-parachute-isolated", crate, canopy);
                presentationSupplyStage = 2;
            }
            else if (presentationSupplyStage == 2)
            {
                if (supply.Phase != AarisTacticalAirdrop.AirdropPhase.Landed) return;
                var smoke = (GameObject)Read(supply, "smoke");
                var crate = (GameObject)Read(supply, "crate");
                Require(supply.HasLoot && smoke.activeInHierarchy && crate.activeInHierarchy,
                    "LANDED_SUPPLY_HAS_NO_LIVE_LOOT_OR_SMOKE");
                CapturePresentationPhoto("supply-smoke-near-isolated", smoke, crate);
                presentationSupplyStage = 3;
            }
            else if (presentationSupplyStage == 3)
            {
                Require(supply.Phase == AarisTacticalAirdrop.AirdropPhase.Landed && supply.HasLoot,
                    "LANDED_SUPPLY_CHANGED_BEFORE_DISTANT_PHOTO");
                CapturePresentationPhoto("supply-smoke-400m-isolated", (GameObject)Read(supply, "smoke"), null, 400f);
                presentationSupplyStage = 4;
            }
            else
            {
                Require(presentationPhotos.Count == 4, "FOUR_ORDINARY_NATIVE_SUPPLY_PHOTOS_REQUIRED");
                Check(true, "Native supply shader and cargo screenshots recorded after normal airdrop Update phases",
                    "Four real camera readbacks; 400m view is isolated, not terrain-occlusion/device evidence");
                phaseStarted = Time.time; tacticalActionStep = 0; phase = 12;
            }
        }

        private static bool PresentationBeforeGlooRelease()
        {
            if (!PresentationOnly || presentationBlockedStage >= 3) return false;
            if (presentationBlockedStage == 0)
            {
                Vector3 ahead = motor.AimCamera.transform.forward; ahead.y = 0f; ahead.Normalize();
                presentationBlock = Box("QA temporary blocked Gloo lane", motor.transform.position + ahead * 1.4f + Vector3.up * 1.1f,
                    new Vector3(.6f, 2.2f, .25f)).gameObject;
                presentationBlock.transform.rotation = Quaternion.LookRotation(ahead);
                Physics.SyncTransforms();
                presentationBlockStarted = Time.time; presentationBlockedStage = 1;
                return true;
            }
            if (presentationBlockedStage == 1)
            {
                Require(Time.time - presentationBlockStarted < 3f, "NATIVE_GLOO_PREVIEW_DID_NOT_REJECT_BLOCKER");
                if (gloo.PlacementValid || Time.time - presentationBlockStarted < .12f) return true;
                Check(gloo.Aiming && gloo.Count == wallsBeforeDeployment,
                    "Blocked placement uses the real red preview without spending a wall");
                RequestScreenshot("gloo-blocked-preview-isolated");
                presentationBlockedStage = 2;
                return true;
            }
            gloo.ReleaseAndDeploy();
            Check(!gloo.Aiming && gloo.Count == wallsBeforeDeployment,
                "Releasing the physically blocked preview cannot create or spend a wall");
            presentationBlock.SetActive(false); Object.Destroy(presentationBlock); presentationBlock = null;
            Physics.SyncTransforms();
            gloo.BeginAim();
            Require(gloo.Aiming && gloo.PlacementValid, "CLEAR_NATIVE_GLOO_PREVIEW_DID_NOT_RECOVER");
            presentationBlockedStage = 3;
            return false;
        }

        private static void PresentationAfterGlooDeployment()
        {
            if (!PresentationOnly) return;
            foreach (var wall in Object.FindObjectsByType<AarisGlooWallHealth>(FindObjectsSortMode.None))
                AarisNativePresentationIsolation.IncludeVisualHierarchy(wall.gameObject);
            RequestScreenshot("gloo-deployed-isolated");
        }

        private static bool PresentationResultComplete()
        {
            if (!PresentationOnly || report.matchesObserved != 2 || resultScreenshotMatch != 2) return false;
            Check(report.completedRestarts == 1 && report.measuredFrames == 0 && presentationPhotos.Count == 4,
                "Presentation run completes both real result screens without claiming a performance sample");
            Finish(true, "");
            return true;
        }

        private static void AddPresentationBounds(GameObject root, ref Bounds bounds, ref bool found)
        {
            Require(root != null && root.activeInHierarchy, "PHOTO_SOURCE_NOT_ACTIVE");
            AarisNativePresentationIsolation.IncludeVisualHierarchy(root);
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(false))
            {
                if (!renderer.enabled) continue;
                if (!found) { bounds = renderer.bounds; found = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
        }

        private static void CapturePresentationPhoto(string name, GameObject source, GameObject other = null, float fixedDistance = 0f)
        {
            Require(pendingPresentationPhoto == null, "ONLY_ONE_NATIVE_SUPPLY_PHOTO_MAY_BE_PENDING");
            string path = Path.Combine(folder, name + ".png");
            Require(!File.Exists(path), "PHOTO_OUTPUT_ALREADY_EXISTS");
            var pending = new PendingPresentationPhoto {
                source = source, other = other, fixedDistance = fixedDistance, path = path,
                started = UnityEditor.EditorApplication.timeSinceStartup,
                evidence = new PresentationPhoto {
                    file = name + ".png", sourceObject = source != null ? source.name : "missing",
                    sourceObject2 = other != null ? other.name : "", requestedFrame = Time.frameCount,
                    requestedUtc = DateTime.UtcNow.ToString("O")
                }
            };
            pendingPresentationPhoto = pending;
            try
            {
                pending.cameraObject = new GameObject("QA temporary actual-supply photo camera", typeof(Camera), typeof(UniversalAdditionalCameraData));
                Camera photo = pending.camera = pending.cameraObject.GetComponent<Camera>();
                photo.enabled = false;
                photo.allowHDR = false; photo.allowDynamicResolution = false;
                photo.depthTextureMode = DepthTextureMode.None;
                photo.cullingMask = 1 << AarisNativePresentationIsolation.VisualLayer;
                photo.clearFlags = CameraClearFlags.SolidColor; photo.backgroundColor = new Color(.11f, .15f, .19f, 1f);
                photo.fieldOfView = 50f; photo.nearClipPlane = .1f; photo.farClipPlane = 2000f;
                photo.aspect = 1280f / 720f; photo.rect = new Rect(0f, 0f, 1f, 1f); photo.depth = 100f;
                var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                Require(pipeline != null && motor != null && motor.AimCamera != null,
                    "PHOTO_MSAA_DIAGNOSTIC_HAS_NO_ACTIVE_PRODUCTION_CAMERA_OR_PIPELINE");
                var evidence = pending.evidence;
                evidence.productionPipeline = pipeline.name;
                evidence.activeBuildTarget = UnityEditor.EditorUserBuildSettings.activeBuildTarget.ToString();
                evidence.productionPipelineMsaaSamples = pipeline.msaaSampleCount;
                evidence.productionCameraAllowsMsaa = motor.AimCamera.allowMSAA;
                evidence.productionCameraTargetMsaaSamples = motor.AimCamera.targetTexture != null
                    ? motor.AimCamera.targetTexture.antiAliasing : 0;
                evidence.qualityAntiAliasing = QualitySettings.antiAliasing;
                var renderer = photo.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer;
                var productionData = motor.AimCamera.GetComponent<UniversalAdditionalCameraData>();
                var productionRenderer = productionData != null ? productionData.scriptableRenderer : pipeline.scriptableRenderer;
                evidence.productionRendererType = productionRenderer.GetType().FullName;
                evidence.productionRendererSupportsMsaa = productionRenderer.supportedRenderingFeatures.msaa;
                evidence.rendererSupportsMsaa = renderer.supportedRenderingFeatures.msaa;
                evidence.requestedMsaaSamples = evidence.productionCameraAllowsMsaa && evidence.productionRendererSupportsMsaa &&
                    evidence.productionPipelineMsaaSamples > 1 ? (evidence.productionCameraTargetMsaaSamples > 0
                        ? evidence.productionCameraTargetMsaaSamples : evidence.productionPipelineMsaaSamples) : 1;
                Require(evidence.requestedMsaaSamples > 1,
                    "PHOTO_MSAA_DIAGNOSTIC_REQUIRES_OBSERVED_MULTISAMPLED_PRODUCTION_CAMERA");
                Require(evidence.rendererSupportsMsaa, "PHOTO_RENDERER_DOES_NOT_SUPPORT_THE_PRODUCTION_MSAA_COUNT");
                photo.allowMSAA = evidence.productionCameraAllowsMsaa;
                var descriptor = new RenderTextureDescriptor(1280, 720, RenderTextureFormat.ARGB32, 24)
                { msaaSamples = evidence.requestedMsaaSamples, bindMS = false,
                    useMipMap = false, autoGenerateMips = false, useDynamicScale = false };
                evidence.supportedMsaaSamples = SystemInfo.GetRenderTextureSupportedMSAASampleCount(descriptor);
                Require(evidence.supportedMsaaSamples == evidence.requestedMsaaSamples,
                    "PHOTO_MSAA_DIAGNOSTIC_CANNOT_SILENTLY_USE_A_LOWER_SUPPORTED_SAMPLE_COUNT");
                pending.target = RenderTexture.GetTemporary(descriptor);
                evidence.targetMsaaSamples = pending.target.antiAliasing;
                Require(pending.target.graphicsFormat == UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm &&
                    pending.target.antiAliasing == evidence.requestedMsaaSamples,
                    "NATIVE_PHOTO_REQUIRES_EXPLICIT_RGBA_PRODUCTION_MATCHED_MSAA_TARGET");
                descriptor.msaaSamples = 1; descriptor.depthBufferBits = 0;
                descriptor.depthStencilFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.None;
                pending.resolved = RenderTexture.GetTemporary(descriptor);
                Require(pending.resolved.graphicsFormat == pending.target.graphicsFormat &&
                    pending.resolved.antiAliasing == 1 && pending.resolved.width == pending.target.width &&
                    pending.resolved.height == pending.target.height,
                    "NATIVE_PHOTO_RESOLVE_REQUIRES_SAME_DIMENSIONS_FORMAT_AND_SINGLE_SAMPLE_DESTINATION");
                evidence.resolvedWidth = pending.resolved.width; evidence.resolvedHeight = pending.resolved.height;
                evidence.resolvedCreatedBeforeEnsure = pending.resolved.IsCreated();
                // The resolve destination has not been camera-bound. Ensure
                // its hardware resource exists using the supported API; keep
                // both this postcondition and the later readback guard strict.
                if (!evidence.resolvedCreatedBeforeEnsure)
                {
                    evidence.resolvedCreateAttempted = true;
                    evidence.resolvedCreateReturned = pending.resolved.Create();
                }
                evidence.resolvedCreatedAfterEnsure = pending.resolved.IsCreated();
                Require(evidence.resolvedCreatedAfterEnsure &&
                    (!evidence.resolvedCreateAttempted || evidence.resolvedCreateReturned),
                    "NATIVE_PHOTO_RESOLVE_HARDWARE_RESOURCE_CREATION_FAILED");
                photo.targetTexture = pending.target;
                UpdatePresentationPhotoCamera(pending);
                // A nonnull targetTexture makes resolveToScreen/rendersOverlayUI
                // false in the installed URP17.3 UniversalCameraData. Canvases
                // remain untouched. Only this owned camera is added to the
                // ordinary native frame loop; no manual render/request occurs.
                RenderPipelineManager.beginCameraRendering += BeginPresentationPhotoCamera;
                RenderPipelineManager.endCameraRendering += EndPresentationPhotoCamera;
                RenderPipelineManager.endContextRendering += EndPresentationPhotoContext;
                Application.logMessageReceived += ObservePresentationPhotoLog;
                photo.enabled = true;
            }
            catch (Exception error)
            {
                pending.evidence.failure = error.ToString();
                if (!presentationPhotos.Contains(pending.evidence)) presentationPhotos.Add(pending.evidence);
                DisposePresentationPhoto(); WritePresentationPhotos("FAIL");
                throw;
            }
        }

        private static void UpdatePresentationPhotoCamera(PendingPresentationPhoto pending)
        {
            Bounds bounds = default; bool found = false;
            AddPresentationBounds(pending.source, ref bounds, ref found);
            if (pending.other != null) AddPresentationBounds(pending.other, ref bounds, ref found);
            Require(found && bounds.size.sqrMagnitude > .1f, "PHOTO_HAS_NO_NATIVE_SOURCE_BOUNDS");
            float distance = pending.fixedDistance > 0f ? pending.fixedDistance :
                Mathf.Max(8f, bounds.extents.magnitude / Mathf.Sin(25f * Mathf.Deg2Rad) * 1.15f);
            // Follow the actual moving source with the QA camera. The aircraft,
            // crate, canopy and smoke continue their ordinary production Update.
            pending.camera.transform.position = bounds.center + new Vector3(.7f, .25f, -1f).normalized * distance;
            pending.camera.transform.LookAt(bounds.center);
            pending.evidence.cameraTarget = bounds.center;
            pending.evidence.distanceToBoundsCenter = distance;
        }

        private static void ObservePresentationPhotoCamera(PendingPresentationPhoto pending)
        {
            Camera photo = pending.camera;
            var evidence = pending.evidence;
            evidence.sourcePosition = pending.source != null ? pending.source.transform.position : Vector3.zero;
            evidence.cameraPosition = photo.transform.position;
            evidence.cameraMask = photo.cullingMask; evidence.cameraType = photo.cameraType.ToString();
            evidence.rendererType = photo.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer.GetType().FullName;
            evidence.targetColorFormat = pending.target.graphicsFormat.ToString();
            evidence.targetDepthFormat = pending.target.depthStencilFormat.ToString();
            evidence.targetMsaaSamples = pending.target.antiAliasing;
            evidence.targetBindTextureMs = pending.target.bindTextureMS;
            evidence.resolvedColorFormat = pending.resolved.graphicsFormat.ToString();
            evidence.resolvedDepthFormat = pending.resolved.depthStencilFormat.ToString();
            evidence.resolvedMsaaSamples = pending.resolved.antiAliasing;
            evidence.resolvedBindTextureMs = pending.resolved.bindTextureMS;
            evidence.resolvedWidth = pending.resolved.width; evidence.resolvedHeight = pending.resolved.height;
            evidence.photoCameraAllowsMsaa = photo.allowMSAA;
            evidence.fieldOfView = photo.fieldOfView; evidence.aspect = photo.aspect;
            evidence.cameraRect = photo.rect; evidence.pixelRect = photo.pixelRect;
            evidence.worldToCameraMatrix = photo.worldToCameraMatrix; evidence.projectionMatrix = photo.projectionMatrix;
            evidence.cameraEnabled = photo.enabled; evidence.ownsTargetTexture = photo.targetTexture == pending.target;
            evidence.elapsedWallSeconds = UnityEditor.EditorApplication.timeSinceStartup - pending.started;
        }

        private static object ReadPhotoRendererMember(object target, string member)
        {
            // Read-only diagnostics for the exact installed URP. Walk declared
            // members because an internal getter may live on a base class.
            for (Type type = target.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetField(member, Members | System.Reflection.BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(target);
                var property = type.GetProperty(member, Members | System.Reflection.BindingFlags.DeclaredOnly);
                if (property != null) return property.GetValue(target);
            }
            throw new MissingMemberException(target.GetType().FullName, member);
        }

        private static void ObservePresentationPhotoLog(string message, string stack, LogType type)
        {
            var pending = pendingPresentationPhoto;
            if (pending == null || !pending.borrowedVisibility ||
                message.IndexOf("Attempting to render to a depth only surface with no dummy color attachment",
                    StringComparison.Ordinal) < 0) return;
            pending.evidence.depthOnlyAttachmentWarnings++;
            pending.evidence.lastDepthOnlyAttachmentWarning = message + "\n" + stack;
        }

        private static void BeginPresentationPhotoCamera(ScriptableRenderContext context, Camera camera)
        {
            var pending = pendingPresentationPhoto;
            if (pending == null) return;
            if (camera != pending.camera)
            {
                // A missing photo end callback must not leak its borrowed
                // renderer states into the next camera's native culling.
                if (pending.borrowedVisibility)
                {
                    RestorePresentationPhotoVisibility(pending);
                    if (pending.error == null)
                        pending.error = new InvalidOperationException("PHOTO_VISIBILITY_SURVIVED_UNTIL_ANOTHER_CAMERA_BEGIN");
                    if (pending.camera != null) pending.camera.enabled = false;
                }
                return;
            }
            if (pending.completed || pending.error != null) return;
            try
            {
                Require(!pending.borrowedVisibility, "PHOTO_VISIBILITY_WAS_NOT_RESTORED_AFTER_PRIOR_CAMERA");
                Require(camera.enabled && camera.targetTexture == pending.target, "PHOTO_CAMERA_LOST_ITS_OWNED_TARGET");
                var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                Require(camera.allowMSAA && pipeline != null && pipeline.msaaSampleCount > 1 &&
                    camera.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer.supportedRenderingFeatures.msaa &&
                    pending.target.antiAliasing == pending.evidence.requestedMsaaSamples,
                    "PHOTO_NATIVE_MSAA_ELIGIBILITY_CHANGED_BEFORE_RENDER");
                UpdatePresentationPhotoCamera(pending);
                ObservePresentationPhotoCamera(pending);
                var evidence = pending.evidence;
                if (evidence.firstBeginFrame < 0) evidence.firstBeginFrame = Time.frameCount;
                evidence.lastBeginFrame = Time.frameCount;
                // Borrow unrelated visual visibility only inside this camera's
                // begin/end pair. Restore before any other camera or ordinary
                // simulation frame; source renderers/materials are unchanged.
                pending.hidden.Clear(); pending.borrowedVisibility = true;
                foreach (var renderer in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                    if (renderer.enabled && renderer.gameObject.layer == AarisNativePresentationIsolation.VisualLayer &&
                        !renderer.transform.IsChildOf(pending.source.transform) &&
                        (pending.other == null || !renderer.transform.IsChildOf(pending.other.transform)))
                    { pending.hidden.Add(renderer); renderer.enabled = false; }
                evidence.temporarilyHiddenRenderers = pending.hidden.Count;
                evidence.sourceOnlyVisibilityRestored = false;
            }
            catch (Exception error)
            {
                pending.error = error;
                RestorePresentationPhotoVisibility(pending);
            }
        }

        private static void EndPresentationPhotoCamera(ScriptableRenderContext context, Camera camera)
        {
            var pending = pendingPresentationPhoto;
            if (pending == null || camera != pending.camera || pending.completed || pending.error != null) return;
            try
            {
                var evidence = pending.evidence;
                ObservePresentationPhotoCamera(pending);
                Require(pending.borrowedVisibility && evidence.lastBeginFrame == Time.frameCount,
                    "PHOTO_END_HAS_NO_MATCHING_ORDINARY_NATIVE_BEGIN");
                evidence.lastEndFrame = Time.frameCount;
                var nativeRenderer = camera.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer;
                evidence.effectiveDepthPriming = (bool)ReadPhotoRendererMember(nativeRenderer, "useDepthPriming");
                evidence.effectiveDepthPrimingObserved = true;
                evidence.rendererRenderingMode = ReadPhotoRendererMember(nativeRenderer, "renderingModeActual").ToString();
                if (pending.lastCountedEndFrame != Time.frameCount)
                {
                    pending.lastCountedEndFrame = Time.frameCount;
                    evidence.completedNativeFrames++;
                }
                evidence.cameraEnabled = camera.enabled;
                evidence.ownsTargetTexture = camera.targetTexture == pending.target;
                evidence.sourceRenderers = DescribePhotoRenderers(pending.source, pending.other, camera);
                evidence.activeSourceRenderers = evidence.sourceRenderersInFrustum = evidence.colorPassCount = 0;
                evidence.allColorPassesCompiled = true;
                foreach (var renderer in evidence.sourceRenderers)
                {
                    if (!renderer.enabled || renderer.forceRenderingOff || !renderer.activeInHierarchy) continue;
                    evidence.activeSourceRenderers++;
                    if (renderer.intersectsPhotoFrustum) evidence.sourceRenderersInFrustum++;
                    foreach (var pass in renderer.materialPasses)
                    {
                        if (!pass.colorPass) continue;
                        evidence.colorPassCount++;
                        evidence.allColorPassesCompiled &= pass.supported && pass.compiled;
                    }
                }
                evidence.anythingCompiling = UnityEditor.ShaderUtil.anythingCompiling;
                bool ready = !evidence.anythingCompiling && evidence.activeSourceRenderers > 0 &&
                    evidence.sourceRenderersInFrustum > 0 && evidence.colorPassCount > 0 && evidence.allColorPassesCompiled;
                if (!ready) evidence.readyFromFrame = -1;
                else if (evidence.readyFromFrame < 0) evidence.readyFromFrame = Time.frameCount;
                // Distinct natural frames, including a fully settled color
                // variant, are observed before the explicit-target readback.
                if (ready && evidence.completedNativeFrames >= 2 && Time.frameCount - evidence.readyFromFrame >= 1)
                {
                    ReadPresentationPhotoTarget(pending);
                    pending.completed = true;
                    camera.enabled = false;
                }
            }
            catch (Exception error)
            {
                pending.error = error;
                if (camera != null) camera.enabled = false;
            }
            finally { RestorePresentationPhotoVisibility(pending); }
        }

        private static void EndPresentationPhotoContext(ScriptableRenderContext context, List<Camera> cameras)
        {
            var pending = pendingPresentationPhoto;
            if (pending == null || !pending.borrowedVisibility) return;
            // This callback is restoration-only. It does not assume ownership
            // of the implicit GameView framebuffer and never reads its pixels.
            RestorePresentationPhotoVisibility(pending);
            if (pending.error == null)
                pending.error = new InvalidOperationException("PHOTO_CAMERA_CONTEXT_ENDED_WITHOUT_MATCHING_END_CAMERA");
            if (pending.camera != null) pending.camera.enabled = false;
        }

        private static void RestorePresentationPhotoVisibility(PendingPresentationPhoto pending)
        {
            if (pending == null || !pending.borrowedVisibility) return;
            int restored = 0;
            foreach (var renderer in pending.hidden)
                if (renderer != null) { renderer.enabled = true; if (renderer.enabled) restored++; }
            pending.evidence.restoredRendererCount = restored;
            pending.evidence.sourceOnlyVisibilityRestored = restored == pending.hidden.Count;
            pending.hidden.Clear(); pending.borrowedVisibility = false;
            if (!pending.evidence.sourceOnlyVisibilityRestored && pending.error == null)
                pending.error = new InvalidOperationException("PHOTO_BORROWED_RENDERER_VISIBILITY_RESTORATION_FAILED");
        }

        private static void ReadPresentationPhotoTarget(PendingPresentationPhoto pending)
        {
            Camera photo = pending.camera;
            RenderTexture texture = pending.target, resolved = pending.resolved, previous = RenderTexture.active;
            var pixels = new Texture2D(1280, 720, TextureFormat.RGBA32, false, true);
            try
            {
                Require(photo.targetTexture == texture && texture.IsCreated(), "NATIVE_PHOTO_COLOR_TARGET_NOT_CREATED");
                pending.evidence.resolvedCreatedBeforeReadback = resolved != null && resolved.IsCreated();
                Require(resolved != null && pending.evidence.resolvedCreatedBeforeReadback && resolved.antiAliasing == 1 &&
                    resolved.graphicsFormat == texture.graphicsFormat && resolved.width == texture.width &&
                    resolved.height == texture.height, "NATIVE_PHOTO_RESOLVE_TARGET_NOT_VALID created=" +
                    pending.evidence.resolvedCreatedBeforeReadback + " size=" + pending.evidence.resolvedWidth + "x" +
                    pending.evidence.resolvedHeight + " format=" + pending.evidence.resolvedColorFormat +
                    " samples=" + pending.evidence.resolvedMsaaSamples);
                // The owned camera uses the actual active production sample
                // count. Resolve only its completed native frame; the readback
                // target is a distinct same-format, same-size single sample.
                texture.ResolveAntiAliasedSurface(resolved);
                pending.evidence.explicitResolveCompleted = true;
                RenderTexture.active = resolved;
                // Unity6000.3 documents endCameraRendering for URP ReadPixels.
                // This resolved target is explicitly owned, RGBA and single-sample;
                // no GameView/backbuffer or asynchronous screenshot inference.
                pixels.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0, false); pixels.Apply(false);
                Color32[] data = pixels.GetPixels32(); Color32 background = data[0];
                int foreground = 0, magenta = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    Color32 color = data[i];
                    if (Mathf.Abs(color.r - background.r) + Mathf.Abs(color.g - background.g) + Mathf.Abs(color.b - background.b) > 24) foreground++;
                    if (color.r > 200 && color.b > 200 && color.g < 80) magenta++;
                }
                bool visible = foreground > (pending.fixedDistance > 0f ? 32 : 100) && magenta < data.Length / 200;
                byte[] png = pixels.EncodeToPNG(); Require(png.Length > 1024, "NATIVE_PNG_READBACK_EMPTY");
                File.WriteAllBytes(pending.path, png);
                var evidence = pending.evidence;
                evidence.sourcePosition = pending.source.transform.position;
                evidence.cameraPosition = photo.transform.position;
                evidence.cameraMask = photo.cullingMask; evidence.nativeFrame = Time.frameCount;
                evidence.unscaledSeconds = Time.unscaledTime; evidence.foregroundPixels = foreground; evidence.magentaPixels = magenta;
                bool resolvedPathValid = evidence.effectiveDepthPrimingObserved && !evidence.effectiveDepthPriming &&
                    evidence.depthOnlyAttachmentWarnings == 0 && evidence.explicitResolveCompleted;
                evidence.passed = visible && resolvedPathValid; evidence.cameraType = photo.cameraType.ToString();
                evidence.rendererType = photo.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer.GetType().FullName;
                evidence.targetColorFormat = texture.graphicsFormat.ToString(); evidence.targetDepthFormat = texture.depthStencilFormat.ToString();
                evidence.targetMsaaSamples = texture.antiAliasing; evidence.actualClearPixel = background;
                evidence.readbackFormat = pixels.format.ToString();
                evidence.fieldOfView = photo.fieldOfView; evidence.aspect = photo.aspect;
                evidence.cameraRect = photo.rect; evidence.pixelRect = photo.pixelRect;
                evidence.worldToCameraMatrix = photo.worldToCameraMatrix; evidence.projectionMatrix = photo.projectionMatrix;
                evidence.completedUtc = DateTime.UtcNow.ToString("O");
                evidence.elapsedWallSeconds = UnityEditor.EditorApplication.timeSinceStartup - pending.started;
                presentationPhotos.Add(evidence);
                // Actual pixels/metadata survive a failed foreground assertion.
                WritePresentationPhotos(evidence.passed ? "RUNNING" : "FAIL");
                Require(visible, "NATIVE_SUPPLY_PHOTO_BLANK_OR_MAGENTA_" + evidence.file +
                    " foreground=" + foreground + " magenta=" + magenta + " mask=" + photo.cullingMask);
                Require(resolvedPathValid, "NATIVE_SUPPLY_PHOTO_MSAA_PATH_OR_DEPTH_ATTACHMENT_DIAGNOSTIC_FAILED_" + evidence.file);
                report.screenshots.Add(evidence.file);
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(pixels);
            }
        }

        private static bool PollPresentationPhoto()
        {
            var pending = pendingPresentationPhoto;
            if (pending == null) return false;
            if (pending.error == null && !pending.completed && UnityEditor.EditorApplication.timeSinceStartup - pending.started >= 15d)
                pending.error = new TimeoutException("ORDINARY_NATIVE_SUPPLY_PHOTO_READINESS_TIMEOUT_" + pending.evidence.file +
                    " begins=" + pending.evidence.firstBeginFrame + "/" + pending.evidence.lastBeginFrame +
                    " ends=" + pending.evidence.completedNativeFrames + " compiling=" + pending.evidence.anythingCompiling);
            if (pending.error != null)
            {
                Exception error = pending.error;
                pending.evidence.failure = error.ToString();
                pending.evidence.completedUtc = DateTime.UtcNow.ToString("O");
                pending.evidence.elapsedWallSeconds = UnityEditor.EditorApplication.timeSinceStartup - pending.started;
                if (!presentationPhotos.Contains(pending.evidence)) presentationPhotos.Add(pending.evidence);
                DisposePresentationPhoto(); WritePresentationPhotos("FAIL");
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
            if (!pending.completed) return true;
            DisposePresentationPhoto(); WritePresentationPhotos("RUNNING");
            return false;
        }

        private static void DisposePresentationPhoto()
        {
            var pending = pendingPresentationPhoto;
            RenderPipelineManager.beginCameraRendering -= BeginPresentationPhotoCamera;
            RenderPipelineManager.endCameraRendering -= EndPresentationPhotoCamera;
            RenderPipelineManager.endContextRendering -= EndPresentationPhotoContext;
            Application.logMessageReceived -= ObservePresentationPhotoLog;
            if (pending == null) return;
            try
            {
                RestorePresentationPhotoVisibility(pending);
                if (pending.camera != null) { pending.camera.enabled = false; pending.camera.targetTexture = null; }
                if (pending.target != null) { RenderTexture.ReleaseTemporary(pending.target); pending.target = null; }
                if (pending.resolved != null) { RenderTexture.ReleaseTemporary(pending.resolved); pending.resolved = null; }
                if (pending.cameraObject != null) { Object.DestroyImmediate(pending.cameraObject); pending.cameraObject = null; }
                pending.evidence.resourcesDisposed = pending.target == null && pending.resolved == null &&
                    pending.cameraObject == null && !pending.borrowedVisibility;
            }
            finally { pendingPresentationPhoto = null; }
        }

        private static PresentationSourceRenderer[] DescribePhotoRenderers(GameObject source, GameObject other, Camera photo = null)
        {
            var entries = new List<PresentationSourceRenderer>();
            Plane[] planes = photo != null ? GeometryUtility.CalculateFrustumPlanes(photo) : null;
            foreach (GameObject root in new[] { source, other })
            {
                if (root == null) continue;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    Material[] materials = renderer.sharedMaterials;
                    var shaders = new string[materials.Length];
                    var passes = new List<ShaderPassObservation>();
                    for (int i = 0; i < materials.Length; i++)
                    {
                        shaders[i] = materials[i] != null && materials[i].shader != null
                            ? materials[i].shader.name + " supported=" + materials[i].shader.isSupported : "missing";
                        passes.AddRange(ObserveMaterialPasses(materials[i]));
                    }
                    entries.Add(new PresentationSourceRenderer {
                        name = renderer.name, hierarchyPath = HierarchyPath(renderer.transform),
                        layer = renderer.gameObject.layer, enabled = renderer.enabled,
                        activeInHierarchy = renderer.gameObject.activeInHierarchy, isVisible = renderer.isVisible,
                        intersectsPhotoFrustum = planes != null && GeometryUtility.TestPlanesAABB(planes, renderer.bounds),
                        viewportCenter = photo != null ? photo.WorldToViewportPoint(renderer.bounds.center) : Vector3.zero,
                        forceRenderingOff = renderer.forceRenderingOff, boundsCenter = renderer.bounds.center,
                        boundsSize = renderer.bounds.size, materialShaders = shaders, materialPasses = passes.ToArray()
                    });
                }
            }
            return entries.ToArray();
        }
        private static void WritePresentationPhotos(string result)
        {
            if (!PresentationOnly || string.IsNullOrEmpty(folder)) return;
            File.WriteAllText(Path.Combine(folder, "presentation-photos.json"), JsonUtility.ToJson(new PresentationPhotoReport {
                result = result, unity = Application.unityVersion,
                sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT"), photos = presentationPhotos
            }, true));
        }

        private static void CleanupPresentation(bool success)
        {
            if (!PresentationOnly) return;
            AarisNativePresentationIsolation.BeforeGameCameraRender -= RefreshPresentationVisuals;
            DisposePresentationPhoto();
            CleanupPresentationDamageCapture();
            if (presentationBlock != null) { presentationBlock.SetActive(false); Object.Destroy(presentationBlock); presentationBlock = null; }
            if (presentationFloorPaint != null) { Object.Destroy(presentationFloorPaint); presentationFloorPaint = null; }
            WritePresentationPhotos(success ? "PASS" : "FAIL");
            AarisNativePresentationIsolation.QuiesceAndRestoreBeforeLeavingPlay();
        }
    }
}
#endif
