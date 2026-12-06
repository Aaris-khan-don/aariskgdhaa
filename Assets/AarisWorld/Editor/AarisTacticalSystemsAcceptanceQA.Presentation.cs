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
            public string file, sourceObject, sourceObject2, readback = "Actual Unity URP SingleCameraRequest + ReadPixels";
            public Vector3 cameraPosition, cameraTarget, sourcePosition;
            public int width = 1280, height = 720, cameraMask, nativeFrame, foregroundPixels, magentaPixels;
            public float distanceToBoundsCenter, unscaledSeconds;
            public bool passed;
            public string cameraType, rendererType, targetColorFormat, targetDepthFormat;
            public int targetMsaaSamples;
            public PresentationSourceRenderer[] sourceRenderers;
        }
        [Serializable] private sealed class PresentationSourceRenderer
        {
            public string name;
            public int layer;
            public bool enabled, forceRenderingOff;
            public Vector3 boundsCenter, boundsSize;
            public string[] materialShaders;
        }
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
                "Supply photo targets use explicit ARGB32 color, single-sample MSAA1 and HDRoff. " +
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
            if (!PresentationOnly || presentationBoarding || report.matchesObserved != 0) return false;
            Require(motor.gameObject.layer == 8, "PRESENTATION_PLAYER_LAYER_MISMATCH");
            presentationBoarding = true;
            RefreshPresentationVisuals();
            RequestScreenshot("boarding-aircraft-isolated");
            return true;
        }

        private static bool PresentationDuringFreefall()
        {
            if (!PresentationOnly || presentationFreefall || report.matchesObserved != 1 ||
                Time.time - phaseStarted < .2f) return false;
            presentationFreefall = true;
            Require(drop.IsFreefall, "FREEFALL_PHOTO_HAS_NO_NATIVE_FREEFALL");
            RefreshPresentationVisuals(); RequestScreenshot("freefall-isolated");
            return true;
        }

        private static bool PresentationBeforeLandingSupport()
        {
            if (!PresentationOnly || presentationCanopy || report.matchesObserved != 1) return false;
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
            else
            {
                if (supply.Phase != AarisTacticalAirdrop.AirdropPhase.Landed) return;
                var smoke = (GameObject)Read(supply, "smoke");
                var crate = (GameObject)Read(supply, "crate");
                Require(supply.HasLoot && smoke.activeInHierarchy && crate.activeInHierarchy,
                    "LANDED_SUPPLY_HAS_NO_LIVE_LOOT_OR_SMOKE");
                CapturePresentationPhoto("supply-smoke-near-isolated", smoke, crate);
                CapturePresentationPhoto("supply-smoke-400m-isolated", smoke, null, 400f);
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
            Bounds bounds = default; bool found = false;
            AddPresentationBounds(source, ref bounds, ref found);
            if (other != null) AddPresentationBounds(other, ref bounds, ref found);
            Require(found && bounds.size.sqrMagnitude > .1f, "PHOTO_HAS_NO_NATIVE_SOURCE_BOUNDS");
            string path = Path.Combine(folder, name + ".png");
            Require(!File.Exists(path), "PHOTO_OUTPUT_ALREADY_EXISTS");
            var photoObject = new GameObject("QA temporary actual-supply photo camera", typeof(Camera), typeof(UniversalAdditionalCameraData));
            var photo = photoObject.GetComponent<Camera>();
            photo.enabled = false;
            photo.allowHDR = false; photo.allowMSAA = false; photo.allowDynamicResolution = false;
            photo.depthTextureMode = DepthTextureMode.None;
            photo.cullingMask = 1 << AarisNativePresentationIsolation.VisualLayer;
            photo.clearFlags = CameraClearFlags.SolidColor; photo.backgroundColor = new Color(.11f, .15f, .19f, 1f);
            photo.fieldOfView = 50f; photo.nearClipPlane = .1f; photo.farClipPlane = 2000f;
            float distance = fixedDistance > 0f ? fixedDistance : Mathf.Max(8f, bounds.extents.magnitude / Mathf.Sin(25f * Mathf.Deg2Rad) * 1.15f);
            photo.transform.position = bounds.center + new Vector3(.7f, .25f, -1f).normalized * distance;
            photo.transform.LookAt(bounds.center);
            // Explicit color/depth target and the documented URP off-loop
            // request keep this capture independent of GameView MSAA/HDR.
            var descriptor = new RenderTextureDescriptor(1280, 720, RenderTextureFormat.ARGB32, 24)
            { msaaSamples = 1, useMipMap = false, autoGenerateMips = false, useDynamicScale = false };
            var texture = RenderTexture.GetTemporary(descriptor);
            RenderTexture previous = RenderTexture.active;
            var pixels = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            var temporarilyHidden = new List<Renderer>();
            try
            {
                Require(texture.graphicsFormat != UnityEngine.Experimental.Rendering.GraphicsFormat.None &&
                    texture.antiAliasing == 1, "NATIVE_PHOTO_REQUIRES_SINGLE_SAMPLE_COLOR_TARGET");
                // A photo's foreground check must refer to its actual supply
                // object, not a nearby floor or other already admitted visual.
                // Render synchronously, then restore all renderer states before
                // another natural runtime frame can advance.
                foreach (var renderer in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                    if (renderer.enabled && renderer.gameObject.layer == AarisNativePresentationIsolation.VisualLayer &&
                        !renderer.transform.IsChildOf(source.transform) &&
                        (other == null || !renderer.transform.IsChildOf(other.transform)))
                    { temporarilyHidden.Add(renderer); renderer.enabled = false; }
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = texture };
                Require(RenderPipeline.SupportsRenderRequest(photo, request), "NATIVE_URP_SINGLE_CAMERA_REQUEST_UNSUPPORTED");
                RenderPipeline.SubmitRenderRequest(photo, request);
                RenderTexture.active = texture;
                pixels.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0, false); pixels.Apply(false);
                Color32[] data = pixels.GetPixels32(); Color32 background = data[0];
                int foreground = 0, magenta = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    Color32 color = data[i];
                    if (Mathf.Abs(color.r - background.r) + Mathf.Abs(color.g - background.g) + Mathf.Abs(color.b - background.b) > 24) foreground++;
                    if (color.r > 200 && color.b > 200 && color.g < 80) magenta++;
                }
                bool visible = foreground > (fixedDistance > 0f ? 32 : 100) && magenta < data.Length / 200;
                // Preserve the actual pixels and diagnostic metadata before
                // asserting. A failed native photo stays failed and reviewable.
                byte[] png = pixels.EncodeToPNG(); Require(png.Length > 1024, "NATIVE_PNG_READBACK_EMPTY");
                File.WriteAllBytes(path, png);
                presentationPhotos.Add(new PresentationPhoto {
                    file = name + ".png", sourceObject = source.name, sourceObject2 = other != null ? other.name : "",
                    sourcePosition = source.transform.position, cameraPosition = photo.transform.position,
                    cameraTarget = bounds.center, distanceToBoundsCenter = distance,
                    cameraMask = photo.cullingMask, nativeFrame = Time.frameCount,
                    unscaledSeconds = Time.unscaledTime, foregroundPixels = foreground, magentaPixels = magenta,
                    passed = visible, cameraType = photo.cameraType.ToString(),
                    rendererType = photo.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer.GetType().FullName,
                    targetColorFormat = texture.graphicsFormat.ToString(), targetDepthFormat = texture.depthStencilFormat.ToString(),
                    targetMsaaSamples = texture.antiAliasing, sourceRenderers = DescribePhotoRenderers(source, other)
                });
                WritePresentationPhotos(visible ? "RUNNING" : "FAIL");
                Require(visible, "NATIVE_SUPPLY_PHOTO_BLANK_OR_MAGENTA_" + name +
                    " foreground=" + foreground + " magenta=" + magenta + " mask=" + photo.cullingMask);
                report.screenshots.Add(name + ".png");
            }
            finally
            {
                foreach (var renderer in temporarilyHidden) if (renderer != null) renderer.enabled = true;
                photo.targetTexture = null; RenderTexture.active = previous;
                Object.DestroyImmediate(pixels); RenderTexture.ReleaseTemporary(texture); Object.DestroyImmediate(photoObject);
            }
        }

        private static PresentationSourceRenderer[] DescribePhotoRenderers(GameObject source, GameObject other)
        {
            var entries = new List<PresentationSourceRenderer>();
            foreach (GameObject root in new[] { source, other })
            {
                if (root == null) continue;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    Material[] materials = renderer.sharedMaterials;
                    var shaders = new string[materials.Length];
                    for (int i = 0; i < materials.Length; i++)
                        shaders[i] = materials[i] != null && materials[i].shader != null
                            ? materials[i].shader.name + " supported=" + materials[i].shader.isSupported : "missing";
                    entries.Add(new PresentationSourceRenderer {
                        name = renderer.name, layer = renderer.gameObject.layer, enabled = renderer.enabled,
                        forceRenderingOff = renderer.forceRenderingOff, boundsCenter = renderer.bounds.center,
                        boundsSize = renderer.bounds.size, materialShaders = shaders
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
            CleanupPresentationDamageCapture();
            if (presentationBlock != null) { presentationBlock.SetActive(false); Object.Destroy(presentationBlock); presentationBlock = null; }
            if (presentationFloorPaint != null) { Object.Destroy(presentationFloorPaint); presentationFloorPaint = null; }
            WritePresentationPhotos(success ? "PASS" : "FAIL");
            AarisNativePresentationIsolation.QuiesceAndRestoreBeforeLeavingPlay();
        }
    }
}
#endif
