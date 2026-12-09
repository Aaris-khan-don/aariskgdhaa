#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        [Serializable]
        private sealed class DamageCaptureEvidence
        {
            public string result = "RUNNING", unity, sourceCommit;
            public string scope = "Presentation-only native frame fixture: actual accepted bullet, explosion and zone damage in Update; " +
                "actual pooled HUD observed after its ordinary LateUpdate; ScreenCapture PNG checked in the central damage annulus. " +
                "No production expiry, color, geometry or rendering method is modified.";
            public int damageFrame, captureFrame, inspectedFrame, activeDirectionalArcs, centralRedPixels;
            public float damageTime, captureTime, captureUnscaledTime, healthAfterDamage, zoneArcAlpha;
            public bool ringActive, zoneArcActive, zoneBearingVerified, combatBearingsVerified, realPngReadbackVerified;
            public bool nativeRenderersVerified;
            public int nativeDirectionalMeshes;
            public bool captureAnythingCompiling, completeObservedAnythingCompiling, editorAsyncShaderCompilation;
            public DamageRendererSnapshot[] captureRenderers, completeObservedRenderers;
            public int realRivalDeaths, playerEliminationsBefore, playerEliminationsAfter;
            public Vector2 centre;
            public float innerPixelRadius, outerPixelRadius;
            public float[] directionalAlpha = new float[4], directionalAngle = new float[4];
        }

        [Serializable] private sealed class DamageRendererSnapshot
        {
            public string name, hierarchyPath, canvasMode, mainTexture, mainTextureType, material, shader;
            public int nativeFrame, layer, materialCount, absoluteDepth, sortingOrder, textureWidth, textureHeight;
            public float time, unscaledTime, rendererAlpha, inheritedAlpha, minimumVertexAlpha, maximumVertexAlpha;
            public bool componentPresentBeforeGetter, activeInHierarchy, graphicEnabled, canvasEnabled, cull,
                cullTransparentMesh, hasRectClipping, textureIsWhite, shaderSupported, meshPresent, meshReadable;
            public Color graphicColor, rendererColor, minimumVertexColor, maximumVertexColor;
            public int vertices, indices, colorCount, uvCount;
            public Bounds meshBounds;
            public Rect screenBounds;
            public Vector2 minimumUv, maximumUv;
            public ShaderPassObservation[] materialPasses;
        }

        [Serializable] private sealed class ShaderPassObservation
        {
            public string material, shader, passName, lightMode;
            public int passIndex;
            public bool supported, compiled, colorPass;
        }
        [Serializable] private sealed class BoardingShaderReadiness
        {
            public string sourceCommit, unity;
            public string scope = "Read-only Editor shader observations before the actual boarding ScreenCapture. " +
                "Two native frames with no asynchronous compilation and all active aircraft URP color passes compiled are required. " +
                "No pass is force-compiled, material replaced, rendering method invoked, or persistent Editor preference changed.";
            public int observations, firstObservedFrame, lastObservedFrame, consecutiveReadyFromFrame = -1,
                acceptedFrame = -1, enabledRendererCount, colorPassCount;
            public float firstObservedUnscaledTime, lastObservedUnscaledTime;
            public bool editorAsyncShaderCompilation, anythingCompiling, allColorPassesCompiled, settled;
            public ShaderPassObservation[] materialPasses;
        }

        [Serializable] private sealed class CharacterCaptureFrame
        {
            public string file, dropPhase, telemetryText;
            public int frame, telemetryAltitude, telemetrySpeedKmh;
            public float time, unscaledTime;
            public bool hasWorkingHumanoid, presentationPaused, importedVisualActive;
            public bool editorAsyncShaderCompilation, anythingCompiling;
            public PresentationSourceRenderer[] playerRenderers;
        }
        [Serializable] private sealed class CharacterCaptureFrames
        {
            public string sourceCommit, unity;
            public string scope = "Actual player renderers and flight telemetry observed in the native pre-camera callback after production LateUpdate immediately before ScreenCapture; no character visibility or pose is altered.";
            public List<CharacterCaptureFrame> frames = new List<CharacterCaptureFrame>();
        }
        private static AarisPlayerActionEdgeProbe presentationDamageFrame;
        private static bool presentationFrameApplied;
        private static DamageCaptureEvidence presentationDamageEvidence;
        private static CharacterCaptureFrames presentationCharacterFrames;
        private static string presentationFrameName;
        private static int captureBulletSlot, captureBlastSlot;
        private static Vector3 captureBulletOrigin, captureBlastOrigin;
        private static HudRectangleEvidence presentationHudRectangles;
        private static BoardingShaderReadiness boardingShaderReadiness;

        private static bool TrySchedulePresentationFrameCapture(string name)
        {
            if (!PresentationOnly || name != "tactical-sound-and-damage-hud" && name != "boarding-aircraft-isolated" &&
                name != "freefall-isolated" && name != "parachute-isolated") return false;
            Require(phase != 7 && phase != 8 && presentationDamageFrame == null,
                "DAMAGE_CAPTURE_MUST_BE_ISOLATED_FROM_PROFILE");
            presentationFrameName = name;
            if (name == "tactical-sound-and-damage-hud")
                presentationDamageEvidence = new DamageCaptureEvidence {
                    unity = Application.unityVersion,
                    sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded"
                };
            Require(AarisPlayerActionEdgeProbe.FrameUpdate == null && AarisPlayerActionEdgeProbe.FrameLateUpdate == null,
                "ANOTHER_NATIVE_INPUT_PROBE_OWNS_THE_PLAYER_LOOP");
            var fixtureObject = new GameObject("QA actual native presentation capture frame");
            presentationDamageFrame = fixtureObject.AddComponent<AarisPlayerActionEdgeProbe>();
            presentationFrameApplied = false;
            AarisPlayerActionEdgeProbe.FrameUpdate = PresentationCaptureUpdate;
            AarisNativePresentationIsolation.BeforeGameCameraRender += PresentationCaptureBeforeRender;
            return true;
        }

        private static bool addedPresentationLoot;

        private static bool ReadyForPresentationFrameInput()
        {
            if (presentationFrameName != "tactical-sound-and-damage-hud") return true;
            if (!(bool)Read(Read(awareness, "minimap"), "HasTerrain")) return false;
            var weaponHud = Object.FindFirstObjectByType<AarisWeaponHUD>();
            if (weaponHud == null) return false;
            var prompt = (Button)Read(weaponHud, "pickupButton");
            if (!prompt.isActiveAndEnabled)
            {
                if (!addedPresentationLoot && inventory.HasGun)
                {
                    if (!inventory.HasStowedGun &&
                        !(bool)Call(inventory, "TryAutoPickup", inventory.Current.CaptureState())) return false;
                    mobileLoot = Object.FindFirstObjectByType<AarisWeaponLootWorld>();
                    PlaceHudLoot("Pistol");
                    addedPresentationLoot = true;
                }
                return false;
            }
            var population = (Array)Read(director, "rivals");
            int alive = 0;
            for (int i = 0; i < population.Length; i++)
            {
                var actor = population.GetValue(i) as Component;
                if (actor != null && !actor.GetComponent<AarisOfflineHealth>().IsDead) alive++;
            }
            return alive >= 3;
        }

        private static void PresentationCaptureUpdate()
        {
            if (presentationFrameApplied || !ReadyForPresentationFrameInput()) return;
            if (presentationFrameName == "tactical-sound-and-damage-hud")
            {
                if (!TryPreparePresentationCompassFixture()) return;
                ApplyFreshPresentationDamage();
            }
            presentationFrameApplied = true;
        }

        private static void PresentationCaptureBeforeRender()
        {
            if (!presentationFrameApplied && presentationFrameName == "tactical-sound-and-damage-hud")
                ObservePresentationCompassPreparation();
            // This is the real Game camera callback after all ordinary
            // MonoBehaviour LateUpdate calls, including awareness order950.
            // The existing Editor-only input probe executes at order300.
            if (!presentationFrameApplied || presentationDamageFrame == null) return;
            if (!CapturePresentationFrame()) return;
            presentationDamageFrame.enabled = false;
            AarisPlayerActionEdgeProbe.FrameUpdate = null;
            AarisNativePresentationIsolation.BeforeGameCameraRender -= PresentationCaptureBeforeRender;
        }

        private static ShaderPassObservation[] ObserveMaterialPasses(Material material)
        {
            if (material == null || material.shader == null) return Array.Empty<ShaderPassObservation>();
            var result = new ShaderPassObservation[material.passCount];
            for (int i = 0; i < result.Length; i++)
            {
                string lightMode = material.shader.FindPassTagValue(i, new ShaderTagId("LightMode")).name;
                result[i] = new ShaderPassObservation {
                    material = material.name, shader = material.shader.name, passIndex = i,
                    passName = material.GetPassName(i), lightMode = lightMode,
                    supported = material.shader.isSupported,
                    compiled = ShaderUtil.IsPassCompiled(material, i),
                    // These are the actual color tags admitted by URP's forward
                    // draw. Depth, shadow and unused GBuffer variants are only
                    // reported; they cannot hold this presentation readiness.
                    colorPass = string.IsNullOrEmpty(lightMode) || lightMode == "SRPDefaultUnlit" ||
                        lightMode == "UniversalForward" || lightMode == "UniversalForwardOnly"
                };
            }
            return result;
        }

        private static bool BoardingShadersReady()
        {
            if (boardingShaderReadiness == null)
                boardingShaderReadiness = new BoardingShaderReadiness {
                    sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded",
                    unity = Application.unityVersion, firstObservedFrame = Time.frameCount,
                    firstObservedUnscaledTime = Time.unscaledTime
                };
            var state = boardingShaderReadiness;
            state.observations++;
            state.lastObservedFrame = Time.frameCount;
            state.lastObservedUnscaledTime = Time.unscaledTime;
            state.editorAsyncShaderCompilation = EditorSettings.asyncShaderCompilation;
            state.anythingCompiling = ShaderUtil.anythingCompiling;
            state.enabledRendererCount = state.colorPassCount = 0;
            state.allColorPassesCompiled = true;
            var materials = new HashSet<Material>();
            var passes = new List<ShaderPassObservation>();
            var plane = Read(drop, "plane") as GameObject;
            Require(plane != null && plane.activeInHierarchy, "BOARDING_SHADER_OBSERVATION_HAS_NO_REAL_PLANE");
            foreach (var renderer in plane.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy) continue;
                state.enabledRendererCount++;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null || !materials.Add(material)) continue;
                    foreach (var pass in ObserveMaterialPasses(material))
                    {
                        passes.Add(pass);
                        if (!pass.colorPass) continue;
                        state.colorPassCount++;
                        state.allColorPassesCompiled &= pass.supported && pass.compiled;
                    }
                }
            }
            state.materialPasses = passes.ToArray();
            bool ready = !state.anythingCompiling && state.enabledRendererCount > 0 &&
                state.colorPassCount > 0 && state.allColorPassesCompiled;
            if (!ready) state.consecutiveReadyFromFrame = -1;
            else if (state.consecutiveReadyFromFrame < 0) state.consecutiveReadyFromFrame = Time.frameCount;
            state.settled = ready && Time.frameCount - state.consecutiveReadyFromFrame >= 2;
            if (state.settled) state.acceptedFrame = Time.frameCount;
            File.WriteAllText(Path.Combine(folder, "presentation-boarding-shader-readiness.json"),
                JsonUtility.ToJson(state, true));
            return state.settled;
        }

        private static string HierarchyPath(Transform transform)
        {
            string path = transform.name;
            for (Transform parent = transform.parent; parent != null; parent = parent.parent)
                path = parent.name + "/" + path;
            return path;
        }

        private static DamageRendererSnapshot ObserveDamageRenderer(MaskableGraphic graphic)
        {
            // Observe the actual component before any Graphic.canvasRenderer
            // getter: that getter can add a missing component in uGUI. This
            // diagnostic must not conceal a missing production renderer.
            var renderer = graphic.GetComponent<CanvasRenderer>();
            var canvas = graphic.canvas;
            var texture = graphic.mainTexture;
            var state = new DamageRendererSnapshot {
                name = graphic.name, hierarchyPath = HierarchyPath(graphic.transform),
                nativeFrame = Time.frameCount, time = Time.time, unscaledTime = Time.unscaledTime,
                layer = graphic.gameObject.layer, componentPresentBeforeGetter = renderer != null,
                activeInHierarchy = graphic.gameObject.activeInHierarchy, graphicEnabled = graphic.enabled,
                graphicColor = graphic.color, screenBounds = ScreenBounds(graphic.rectTransform),
                canvasEnabled = canvas != null && canvas.enabled,
                canvasMode = canvas != null ? canvas.renderMode.ToString() : "missing",
                sortingOrder = canvas != null ? canvas.sortingOrder : -1,
                mainTexture = texture != null ? texture.name : "missing",
                mainTextureType = texture != null ? texture.GetType().Name : "missing",
                textureWidth = texture != null ? texture.width : 0,
                textureHeight = texture != null ? texture.height : 0,
                textureIsWhite = texture == Texture2D.whiteTexture
            };
            if (renderer == null) return state;
            state.cull = renderer.cull;
            state.cullTransparentMesh = renderer.cullTransparentMesh;
            state.hasRectClipping = renderer.hasRectClipping;
            state.rendererColor = renderer.GetColor();
            state.rendererAlpha = renderer.GetAlpha();
            state.inheritedAlpha = renderer.GetInheritedAlpha();
            state.absoluteDepth = renderer.absoluteDepth;
            state.materialCount = renderer.materialCount;
            var material = renderer.materialCount > 0 ? renderer.GetMaterial(0) : null;
            state.material = material != null ? material.name : "missing";
            state.shader = material != null && material.shader != null ? material.shader.name : "missing";
            state.shaderSupported = material != null && material.shader != null && material.shader.isSupported;
            state.materialPasses = ObserveMaterialPasses(material);
            // GetMesh returns the current renderer-owned mesh. Only read it;
            // never rebuild, replace, clear or destroy that production mesh.
            Mesh mesh = renderer.GetMesh();
            state.meshPresent = mesh != null;
            if (mesh == null) return state;
            state.meshReadable = mesh.isReadable;
            state.vertices = mesh.vertexCount;
            state.meshBounds = mesh.bounds;
            for (int i = 0; i < mesh.subMeshCount; i++) state.indices += checked((int)mesh.GetIndexCount(i));
            if (!mesh.isReadable) return state;
            Color32[] colors = mesh.colors32;
            state.colorCount = colors.Length;
            if (colors.Length > 0)
            {
                Color minimum = colors[0], maximum = colors[0];
                foreach (Color32 packed in colors)
                {
                    Color color = packed;
                    minimum = new Color(Mathf.Min(minimum.r, color.r), Mathf.Min(minimum.g, color.g),
                        Mathf.Min(minimum.b, color.b), Mathf.Min(minimum.a, color.a));
                    maximum = new Color(Mathf.Max(maximum.r, color.r), Mathf.Max(maximum.g, color.g),
                        Mathf.Max(maximum.b, color.b), Mathf.Max(maximum.a, color.a));
                }
                state.minimumVertexColor = minimum; state.maximumVertexColor = maximum;
                state.minimumVertexAlpha = minimum.a; state.maximumVertexAlpha = maximum.a;
            }
            Vector2[] uv = mesh.uv;
            state.uvCount = uv.Length;
            if (uv.Length > 0)
            {
                state.minimumUv = state.maximumUv = uv[0];
                foreach (Vector2 point in uv)
                {
                    state.minimumUv = Vector2.Min(state.minimumUv, point);
                    state.maximumUv = Vector2.Max(state.maximumUv, point);
                }
            }
            return state;
        }

        private static DamageRendererSnapshot[] ObserveDamageRenderers()
        {
            var arcs = (Array)Read(awareness, "damageArcs");
            var states = new DamageRendererSnapshot[arcs.Length + 2];
            for (int i = 0; i < arcs.Length; i++) states[i] = ObserveDamageRenderer((MaskableGraphic)arcs.GetValue(i));
            states[arcs.Length] = ObserveDamageRenderer((MaskableGraphic)Read(awareness, "zoneBoundaryDamage"));
            states[arcs.Length + 1] = ObserveDamageRenderer((MaskableGraphic)Read(awareness, "zoneDamage"));
            return states;
        }

        private static bool FreshDamageMeshesValid()
        {
            DamageRendererSnapshot[] states = presentationDamageEvidence.captureRenderers;
            if (states == null || states.Length != 6) return false;
            int directional = 0;
            for (int i = 0; i < states.Length; i++)
            {
                DamageRendererSnapshot state = states[i];
                // Even an inactive pooled graphic must own the required native
                // renderer from construction, without a QA getter adding it.
                if (!state.componentPresentBeforeGetter) return false;
                // This fixture applies damage outside a known safe circle.
                // Confirm the directional zone strip and the inactive fallback.
                if (i == states.Length - 1)
                {
                    if (state.activeInHierarchy) return false;
                    continue;
                }
                bool zone = i == states.Length - 2;
                float opacity = state.minimumVertexAlpha * state.rendererAlpha * state.inheritedAlpha;
                bool fresh = state.activeInHierarchy && opacity > (zone ? .4f : .6f);
                if (!fresh) { if (zone) return false; else continue; }
                if (!state.graphicEnabled || !state.canvasEnabled || state.cull ||
                    !state.meshPresent || !state.meshReadable || !state.shaderSupported || state.materialCount < 1 ||
                    state.vertices != 26 || state.indices != 72 || state.colorCount != state.vertices ||
                    state.minimumVertexColor.r < .95f) return false;
                if (!zone) directional++;
            }
            presentationDamageEvidence.nativeDirectionalMeshes = directional;
            return directional >= 2;
        }

        private static bool CapturePresentationFrame()
        {
            if (presentationFrameName == "tactical-sound-and-damage-hud")
            {
                CaptureFreshPresentationDamage();
                return true;
            }
            var flightHud = Read(drop, "hud");
            Require(flightHud != null, "NATIVE_FLIGHT_HUD_MISSING_AT_CAPTURE");
            var telemetry = (Text)Read(flightHud, "altitude");
            if (!(bool)Read(flightHud, "hasTelemetry") || telemetry == null || telemetry.text.Contains("--") ||
                (AarisOfflineDrop.DropPhase)Read(flightHud, "lastTelemetryPhase") != drop.Phase) return false;
            int altitude = (int)Read(flightHud, "lastAltitudeMetres");
            int speed = (int)Read(flightHud, "lastSpeedKmh");
            if (presentationFrameName == "boarding-aircraft-isolated")
            {
                if (!BoardingShadersReady()) return false;
                int expected = Mathf.RoundToInt(Vector3.Distance((Vector3)Read(drop, "pathStart"), (Vector3)Read(drop, "pathEnd")) /
                    Mathf.Max(.01f, (float)Read(drop, "pathDuration")) * 3.6f);
                Check(drop.Phase == AarisOfflineDrop.DropPhase.InPlane &&
                    (AarisOfflineDrop.DropPhase)Read(flightHud, "lastTelemetryPhase") == AarisOfflineDrop.DropPhase.InPlane &&
                    altitude > 0 && speed == expected && speed > 0,
                    "Native boarding HUD displays actual aircraft altitude and authoritative route speed",
                    "altitude=" + altitude + "m; speed=" + speed + "km/h; frame=" + Time.frameCount);
            }
            var visual = motor.GetComponent<AarisCharacterVisual>();
            Require(visual != null, "NATIVE_CHARACTER_VISUAL_MISSING_AT_CAPTURE");
            var imported = Read(visual, "visual") as GameObject;
            if (presentationCharacterFrames == null)
                presentationCharacterFrames = new CharacterCaptureFrames {
                    sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded",
                    unity = Application.unityVersion
                };
            presentationCharacterFrames.frames.Add(new CharacterCaptureFrame {
                file = presentationFrameName + ".png", dropPhase = drop.Phase.ToString(), telemetryText = telemetry.text,
                frame = Time.frameCount, time = Time.time, unscaledTime = Time.unscaledTime,
                telemetryAltitude = altitude, telemetrySpeedKmh = speed,
                hasWorkingHumanoid = visual.HasWorkingHumanoid,
                editorAsyncShaderCompilation = EditorSettings.asyncShaderCompilation,
                anythingCompiling = ShaderUtil.anythingCompiling,
                presentationPaused = (bool)Read(visual, "presentationPaused"),
                importedVisualActive = imported != null && imported.activeInHierarchy,
                playerRenderers = DescribePhotoRenderers(motor.gameObject, null)
            });
            File.WriteAllText(Path.Combine(folder, "presentation-character-frames.json"), JsonUtility.ToJson(presentationCharacterFrames, true));
            Canvas.ForceUpdateCanvases();
            MarkScreenshotCaptureIssued();
            ScreenCapture.CaptureScreenshot(pendingScreenshot);
            return true;
        }

        private static void ApplyFreshPresentationDamage()
        {
            Require(health != null && !health.IsDead && damageActor != null && awareness != null,
                "NATIVE_DAMAGE_CAPTURE_ACTORS_MISSING");
            // Three genuine authoritative rival deaths populate all real
            // kill-feed rows. This visual fixture does not run the 100-live
            // stress window and never calls NotifyElimination directly.
            var population = (Array)Read(director, "rivals");
            presentationDamageEvidence.playerEliminationsBefore = AarisTacticalAwareness.PlayerEliminations;
            for (int i = 0; i < population.Length && presentationDamageEvidence.realRivalDeaths < 3; i++)
            {
                var actor = population.GetValue(i) as Component;
                if (actor == null) continue;
                var victim = actor.GetComponent<AarisOfflineHealth>();
                if (victim == null || victim.IsDead) continue;
                victim.ApplyHitDamage(10000f, motor.gameObject, presentationDamageEvidence.realRivalDeaths == 2);
                Require(victim.IsDead && victim.KillingAttacker == motor.gameObject, "NATIVE_FEED_VICTIM_NOT_AUTHORITATIVE");
                presentationDamageEvidence.realRivalDeaths++;
            }
            presentationDamageEvidence.playerEliminationsAfter = AarisTacticalAwareness.PlayerEliminations;
            Require(presentationDamageEvidence.realRivalDeaths == 3 &&
                presentationDamageEvidence.playerEliminationsAfter == presentationDamageEvidence.playerEliminationsBefore + 3,
                "NATIVE_CAPTURE_FEED_DID_NOT_CONFIRM_THREE_REAL_DEATHS");
            Vector3 here = motor.transform.position;
            captureBulletOrigin = here + Vector3.right * 10f;
            captureBlastOrigin = here + Vector3.left * 7f;
            damageActor.transform.position = captureBulletOrigin;
            int cursor = (int)Read(awareness, "damageCursor");
            int slotCount = ((Array)Read(awareness, "damageArcs")).Length;
            captureBulletSlot = cursor % slotCount;
            captureBlastSlot = (cursor + 1) % slotCount;
            health.ApplyHitDamage(2f, damageActor, false);
            health.ApplyExplosionDamage(2f, damageActor, captureBlastOrigin);
            health.ApplyDamage(1f, null);
            Require(AarisTacticalAwareness.ActiveDamageArcs >= 3, "FRESH_REAL_DAMAGE_DID_NOT_REACH_HUD");
            // Keep all three auditory symbols visible on this exact slow-host
            // capture frame, through the normal range-limited sound queue.
            Require(AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep, here + Vector3.right * 2f, -700001) &&
                AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire, here + Vector3.forward * 3f, -700002) &&
                AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Vehicle, here + Vector3.left * 4f, -700003),
                "PRESENTATION_SOUND_REFRESH_REJECTED");
            // The subsequent expiry assertion waits from the most recent real
            // publication. It still uses the unchanged production lifetimes.
            phaseStarted = Time.time;
            presentationDamageEvidence.damageFrame = Time.frameCount;
            presentationDamageEvidence.damageTime = Time.time;
            presentationDamageEvidence.healthAfterDamage = health.CurrentHealth;
        }

        private static void CaptureFreshPresentationDamage()
        {
            Require(Time.frameCount == presentationDamageEvidence.damageFrame && pendingScreenshot != null,
                "DAMAGE_CAPTURE_WAS_NOT_THE_ACCEPTED_DAMAGE_FRAME");
            Canvas.ForceUpdateCanvases();
            InspectLiveHudRectangles();
            var arcs = (Array)Read(awareness, "damageArcs");
            var ring = (MaskableGraphic)Read(awareness, "zoneDamage");
            var zone = (MaskableGraphic)Read(awareness, "zoneBoundaryDamage");
            for (int i = 0; i < arcs.Length; i++)
            {
                var arc = (MaskableGraphic)arcs.GetValue(i);
                float alpha = arc.color.a * arc.canvasRenderer.GetAlpha() * arc.canvasRenderer.GetInheritedAlpha();
                presentationDamageEvidence.directionalAlpha[i] = alpha;
                presentationDamageEvidence.directionalAngle[i] = arc.rectTransform.localEulerAngles.z;
                if (arc.gameObject.activeInHierarchy && alpha > .6f)
                    presentationDamageEvidence.activeDirectionalArcs++;
            }
            presentationDamageEvidence.ringActive = ring.gameObject.activeInHierarchy;
            presentationDamageEvidence.zoneArcActive = zone.gameObject.activeInHierarchy;
            presentationDamageEvidence.zoneArcAlpha = zone.color.a * zone.canvasRenderer.GetAlpha() *
                zone.canvasRenderer.GetInheritedAlpha();
            Vector3 safeSide = presentationCompassZonePosition - motor.transform.position;
            Vector3 look = motor.AimCamera.transform.forward;
            float heading = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
            float safeBearing = Mathf.Atan2(safeSide.x, safeSide.z) * Mathf.Rad2Deg;
            float expected = 180f - Mathf.DeltaAngle(heading, safeBearing);
            presentationDamageEvidence.zoneBearingVerified =
                Mathf.Abs(Mathf.DeltaAngle(expected, zone.rectTransform.localEulerAngles.z)) < 2f;
            presentationDamageEvidence.combatBearingsVerified =
                CaptureCombatBearingMatches(captureBulletOrigin, captureBulletSlot, heading) &&
                CaptureCombatBearingMatches(captureBlastOrigin, captureBlastSlot, heading);
            var corners = new Vector3[4];
            zone.rectTransform.GetWorldCorners(corners);
            // Measure adjacent edges, so rotating a square around the reticle
            // cannot shrink or inflate the pixel annulus for its red arc.
            float radius = .5f * Mathf.Min(Vector2.Distance(corners[0], corners[1]),
                Vector2.Distance(corners[0], corners[3]));
            presentationDamageEvidence.centre = (corners[0] + corners[2]) * .5f;
            presentationDamageEvidence.innerPixelRadius = Mathf.Max(1f, radius - 22f);
            presentationDamageEvidence.outerPixelRadius = radius + 8f;
            presentationDamageEvidence.captureFrame = Time.frameCount;
            presentationDamageEvidence.captureTime = Time.time;
            presentationDamageEvidence.captureUnscaledTime = Time.unscaledTime;
            Canvas.ForceUpdateCanvases();
            presentationDamageEvidence.editorAsyncShaderCompilation = EditorSettings.asyncShaderCompilation;
            presentationDamageEvidence.captureAnythingCompiling = ShaderUtil.anythingCompiling;
            presentationDamageEvidence.captureRenderers = ObserveDamageRenderers();
            WriteDamageCaptureEvidence();
            MarkScreenshotCaptureIssued();
            ScreenCapture.CaptureScreenshot(pendingScreenshot);
        }

        private static bool CaptureCombatBearingMatches(Vector3 origin, int slot, float heading)
        {
            Vector3 offset = origin - motor.transform.position;
            float bearing = Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg;
            float expected = -Mathf.DeltaAngle(heading, bearing);
            return presentationDamageEvidence.directionalAlpha[slot] > .6f &&
                Mathf.Abs(Mathf.DeltaAngle(expected, presentationDamageEvidence.directionalAngle[slot])) < 2f;
        }

        private static void VerifyPresentationFrameCapture(string path)
        {
            if (!PresentationOnly) return;
            if (Path.GetFileName(path) != "tactical-sound-and-damage-hud.png")
            {
                CleanupPresentationDamageCapture();
                return;
            }
            Require(presentationDamageEvidence != null, "TACTICAL_SCREENSHOT_HAS_NO_NATIVE_DAMAGE_FRAME_EVIDENCE");
            // This second immutable observation is deliberately distinct from
            // the accepted-damage/capture frame. On a slow asynchronous save,
            // ordinary production TTLs may have expired by completion.
            Canvas.ForceUpdateCanvases();
            presentationDamageEvidence.completeObservedAnythingCompiling = ShaderUtil.anythingCompiling;
            presentationDamageEvidence.completeObservedRenderers = ObserveDamageRenderers();
            WriteDamageCaptureEvidence();
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Require(ImageConversion.LoadImage(texture, File.ReadAllBytes(path), false) &&
                    texture.width == 1280 && texture.height == 720, "NATIVE_DAMAGE_PNG_READBACK_INVALID");
                Color32[] pixels = texture.GetPixels32();
                Vector2 centre = presentationDamageEvidence.centre;
                float inner = presentationDamageEvidence.innerPixelRadius * presentationDamageEvidence.innerPixelRadius;
                float outer = presentationDamageEvidence.outerPixelRadius * presentationDamageEvidence.outerPixelRadius;
                int red = 0;
                for (int y = 0; y < texture.height; y++)
                    for (int x = 0; x < texture.width; x++)
                    {
                        float dx = x - centre.x, dy = y - centre.y, squared = dx * dx + dy * dy;
                        if (squared < inner || squared > outer) continue;
                        Color32 pixel = pixels[y * texture.width + x];
                        if (pixel.r > 150 && pixel.r > pixel.g * 1.7f && pixel.r > pixel.b * 1.6f) red++;
                    }
                presentationDamageEvidence.centralRedPixels = red;
                presentationDamageEvidence.inspectedFrame = Time.frameCount;
                presentationDamageEvidence.nativeRenderersVerified = FreshDamageMeshesValid();
                bool valid = red >= 120 && presentationDamageEvidence.nativeRenderersVerified &&
                    presentationDamageEvidence.activeDirectionalArcs >= 2 &&
                    !presentationDamageEvidence.ringActive && presentationDamageEvidence.zoneArcActive &&
                    presentationDamageEvidence.zoneArcAlpha > .4f && presentationDamageEvidence.zoneBearingVerified &&
                    presentationDamageEvidence.combatBearingsVerified &&
                    presentationDamageEvidence.captureFrame == presentationDamageEvidence.damageFrame;
                presentationDamageEvidence.realPngReadbackVerified = valid;
                presentationDamageEvidence.result = valid ? "PASS" : "FAIL";
                WriteDamageCaptureEvidence();
                Check(presentationHudRectangles != null && presentationHudRectangles.passed,
                    "Actual populated HUD keeps discovery, status, badge, sound cues and three elimination rows clear of controls",
                    presentationHudRectangles == null ? "missing native geometry" : string.Join("; ", presentationHudRectangles.failures));
                Check(presentationHudRectangles != null && presentationHudRectangles.soundBearingsVerified &&
                    presentationHudRectangles.visibleEdgeCues == 3,
                    "Three actual sound cues retain camera-relative bearings and remembered-source distances");
                Check(presentationDamageEvidence.realRivalDeaths == 3 && presentationDamageEvidence.playerEliminationsAfter ==
                    presentationDamageEvidence.playerEliminationsBefore + 3,
                    "Native tactical image includes three real authoritative elimination confirmations");
                Check(presentationDamageEvidence.nativeRenderersVerified,
                    "Fresh combat and zone arcs have their real native CanvasRenderer meshes",
                    "combat=" + presentationDamageEvidence.nativeDirectionalMeshes +
                    "; zone alpha=" + presentationDamageEvidence.zoneArcAlpha + "; expected 26 vertices and 72 indices each");
                Check(presentationDamageEvidence.combatBearingsVerified && presentationDamageEvidence.zoneBearingVerified,
                    "Fresh bullet, explosion and zone arcs match their bearings on the actual capture frame");
                Check(valid, "Native tactical PNG contains fresh real damage state and red pixels in the central annulus",
                    "pixels=" + red + "; damage/capture frame=" + presentationDamageEvidence.captureFrame);
            }
            finally
            {
                Object.DestroyImmediate(texture);
                CleanupPresentationDamageCapture();
            }
        }

        [Serializable] private sealed class HudRectangle
        {
            public string name;
            public Rect pixels;
        }
        [Serializable] private sealed class HudRectangleEvidence
        {
            public string sourceCommit, unity, nearbyHint, status;
            public string scope = "Actual populated native world-corner rectangles at the rendered capture frame; no control is moved or hidden by QA.";
            public int frame, visibleFeedRows, weaponControlCount, battleControlCount, visibleEdgeCues;
            public bool passed, badgeVisible, badgeChildrenContained, soundBearingsVerified;
            public List<HudRectangle> rectangles = new List<HudRectangle>();
            public List<string> failures = new List<string>();
            public List<SoundCueGeometryEvidence> soundCues = new List<SoundCueGeometryEvidence>();
            public CompassCaptureEvidence compass;
        }
        [Serializable] private sealed class SoundCueGeometryEvidence
        {
            public int slot, sourceId, expectedDistanceMetres;
            public string kind, actualLabel, expectedLabel;
            public Vector3 sourcePosition, listenerPosition, cameraForward;
            public Vector2 expectedDirection, actualArrowDirection;
            public float bearingDot;
            public Rect fullEnvelope;
        }

        private static Rect RecordHudRect(string name, RectTransform transform)
        {
            Rect rectangle = ScreenBounds(transform);
            presentationHudRectangles.rectangles.Add(new HudRectangle { name = name, pixels = rectangle });
            return rectangle;
        }

        private static void VerifySeparated(string name, Rect a, Rect b)
        {
            if (a.Overlaps(b)) presentationHudRectangles.failures.Add(name);
        }

        private static Rect UnionScreenRects(Rect a, Rect b) => Rect.MinMaxRect(
            Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin),
            Mathf.Max(a.xMax, b.xMax), Mathf.Max(a.yMax, b.yMax));

        private static bool ContainsScreenRect(Rect outer, Rect inner) =>
            inner.xMin >= outer.xMin - .25f && inner.yMin >= outer.yMin - .25f &&
            inner.xMax <= outer.xMax + .25f && inner.yMax <= outer.yMax + .25f;

        private static void InspectBadgeAndSoundCueGeometry(List<HudRectangle> protectedRects)
        {
            var badge = (RectTransform)Read(awareness, "eliminationBadge");
            presentationHudRectangles.badgeVisible = badge.gameObject.activeInHierarchy;
            presentationHudRectangles.badgeChildrenContained = true;
            Rect badgeRect = RecordHudRect("Actual elimination badge", badge);
            if (!presentationHudRectangles.badgeVisible)
                presentationHudRectangles.failures.Add("Authoritative elimination badge was not visible");
            foreach (var child in badge.GetComponentsInChildren<RectTransform>(false))
            {
                if (child == badge) continue;
                Rect childRect = RecordHudRect("Badge child " + child.name, child);
                if (!ContainsScreenRect(badgeRect, childRect))
                {
                    presentationHudRectangles.badgeChildrenContained = false;
                    presentationHudRectangles.failures.Add("Badge child exceeds actual badge bounds: " + child.name);
                }
            }
            foreach (var obstacle in protectedRects)
                VerifySeparated("Elimination badge overlaps " + obstacle.name, badgeRect, obstacle.pixels);
            if (!ContainsScreenRect(Screen.safeArea, badgeRect))
                presentationHudRectangles.failures.Add("Elimination badge exceeds actual screen safe area");
            protectedRects.Add(new HudRectangle { name = "elimination badge", pixels = badgeRect });

            var edges = (Image[])Read(awareness, "edgeSounds");
            var arrows = (Image[])Read(awareness, "edgeDirections");
            var labels = (Text[])Read(awareness, "edgeLabels");
            var sounds = (Array)Read(awareness, "visibleSounds");
            int soundCount = (int)Read(awareness, "visibleSoundCount");
            Require(edges.Length == 3 && arrows.Length == 3 && labels.Length == 3,
                "NATIVE_SOUND_CUE_POOL_CONTRACT_CHANGED");
            Vector3 listener = motor.transform.position;
            Vector3 forward = motor.AimCamera != null ? motor.AimCamera.transform.forward : motor.transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < .0001f) { forward = motor.transform.forward; forward.y = 0f; }
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            presentationHudRectangles.soundBearingsVerified = true;
            for (int i = 0; i < edges.Length; i++)
            {
                if (!edges[i].gameObject.activeInHierarchy) continue;
                presentationHudRectangles.visibleEdgeCues++;
                if (i >= soundCount)
                {
                    presentationHudRectangles.soundBearingsVerified = false;
                    presentationHudRectangles.failures.Add("Visible sound cue has no actual queued source: " + i);
                    continue;
                }
                Rect envelope = UnionScreenRects(RecordHudRect("Sound icon " + i, edges[i].rectTransform),
                    RecordHudRect("Rotated sound bearing arrow " + i, arrows[i].rectTransform));
                envelope = UnionScreenRects(envelope, RecordHudRect("Sound kind and distance " + i, labels[i].rectTransform));
                presentationHudRectangles.rectangles.Add(new HudRectangle { name = "Full sound cue envelope " + i, pixels = envelope });
                foreach (var obstacle in protectedRects)
                    VerifySeparated("Full sound cue " + i + " overlaps " + obstacle.name, envelope, obstacle.pixels);
                if (!ContainsScreenRect(Screen.safeArea, envelope))
                    presentationHudRectangles.failures.Add("Full sound cue exceeds actual screen safe area: " + i);
                // Retaining previous cue envelopes also checks every pair of
                // pooled arrow/icon/label groups, without assuming authored sizes.
                protectedRects.Add(new HudRectangle { name = "full sound cue " + i, pixels = envelope });
                object heard = sounds.GetValue(i);
                Vector3 source = (Vector3)Read(heard, "Position");
                Vector3 delta = source - listener; delta.y = 0f;
                Vector3 direction = delta.normalized;
                Vector2 expected = new Vector2(Vector3.Dot(direction, right), Vector3.Dot(direction, forward));
                Vector3 actualUp = arrows[i].rectTransform.localRotation * Vector3.up;
                Vector2 actual = new Vector2(actualUp.x, actualUp.y).normalized;
                string kind = Read(heard, "Kind").ToString();
                string word = kind == "Footstep" ? "STEP" : kind == "Gunfire" ? "FIRE" : kind == "Vehicle" ? "CAR" : "UNKNOWN";
                int metres = Mathf.Clamp(Mathf.RoundToInt(Vector3.Distance(listener, source)), 0, 120);
                string expectedLabel = word + " " + (metres == 0 ? "<1m" : metres + "m");
                float dot = Vector2.Dot(expected, actual);
                presentationHudRectangles.soundCues.Add(new SoundCueGeometryEvidence {
                    slot = i, sourceId = (int)Read(heard, "SourceId"), expectedDistanceMetres = metres,
                    kind = kind, actualLabel = labels[i].text, expectedLabel = expectedLabel,
                    sourcePosition = source, listenerPosition = listener, cameraForward = forward,
                    expectedDirection = expected, actualArrowDirection = actual, bearingDot = dot, fullEnvelope = envelope
                });
                if (!edges[i].enabled || !arrows[i].enabled || !arrows[i].gameObject.activeInHierarchy ||
                    !labels[i].enabled || !labels[i].gameObject.activeInHierarchy || delta.sqrMagnitude < .0001f ||
                    dot < .999f || labels[i].text != expectedLabel || word == "UNKNOWN")
                {
                    presentationHudRectangles.soundBearingsVerified = false;
                    presentationHudRectangles.failures.Add("Actual queued sound bearing/distance is incorrect: " + i);
                }
            }
            if (presentationHudRectangles.visibleEdgeCues != 3)
                presentationHudRectangles.failures.Add("Expected three real visible pooled sound cues at capture");
        }

        private static void InspectLiveHudRectangles()
        {
            presentationHudRectangles = new HudRectangleEvidence {
                sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded",
                unity = Application.unityVersion, frame = Time.frameCount
            };
            var weaponHud = Object.FindFirstObjectByType<AarisWeaponHUD>();
            var battleHud = Object.FindFirstObjectByType<AarisBattleHUD>();
            Require(weaponHud != null && battleHud != null, "NATIVE_CONTROL_HUDS_MISSING");
            var prompt = (Button)Read(weaponHud, "pickupButton");
            var preview = (Image)Read(weaponHud, "lootPreview");
            var status = (Text)Read(director, "status");
            presentationHudRectangles.nearbyHint = prompt.name;
            presentationHudRectangles.status = status.text;
            if (!prompt.isActiveAndEnabled || !preview.enabled || preview.sprite == null)
                presentationHudRectangles.failures.Add("The actual contextual loot pictogram was not visible");
            if (!status.enabled || !status.gameObject.activeInHierarchy || string.IsNullOrEmpty(status.text) || status.text.Contains("\n"))
                presentationHudRectangles.failures.Add("Actual alive/zone status was not a visible single line");
            Rect statusRect = RecordHudRect("Alive and zone status", status.rectTransform);

            var protectedRects = new List<HudRectangle>();
            foreach (var control in (List<RectTransform>)Read(weaponHud, "hitRects"))
            {
                if (!control.gameObject.activeInHierarchy) continue;
                Rect rectangle = RecordHudRect("Weapon " + control.name, control);
                protectedRects.Add(new HudRectangle { name = "weapon " + control.name, pixels = rectangle });
                VerifySeparated("Alive/zone status overlaps " + control.name, statusRect, rectangle);
                presentationHudRectangles.weaponControlCount++;
            }
            foreach (var control in battleHud.GetComponentsInChildren<RectTransform>(false))
                if (control.name.StartsWith("HUD ", StringComparison.Ordinal))
                {
                    Rect rectangle = RecordHudRect("Battle " + control.name, control);
                    protectedRects.Add(new HudRectangle { name = control.name, pixels = rectangle });
                    presentationHudRectangles.battleControlCount++;
                }
            Rect stick = RecordHudRect("Movement joystick", (RectTransform)Read(battleHud, "moveRing"));
            protectedRects.Add(new HudRectangle { name = "movement joystick", pixels = stick });
            foreach (string field in new[] { "medicalBacking", "wallBacking", "grenadeBacking" })
            {
                var image = (Image)Read(tactical, field);
                Rect rectangle = RecordHudRect(field, image.rectTransform);
                protectedRects.Add(new HudRectangle { name = field, pixels = rectangle });
            }
            var protection = (RectTransform)((RectTransform)Read(tactical, "safe")).Find("Protection");
            protectedRects.Add(new HudRectangle { name = "protection", pixels = RecordHudRect("Protection", protection) });
            bool foundHp = false;
            var feedback = motor.GetComponent<AarisCombatFeedbackHUD>();
            Require(feedback != null, "NATIVE_HP_FEEDBACK_MISSING_AT_CAPTURE");
            foreach (var element in ((Canvas)Read(feedback, "canvas")).GetComponentsInChildren<RectTransform>(false))
                if (element.name == "HP background")
                {
                    protectedRects.Add(new HudRectangle { name = "HP background", pixels = RecordHudRect("HP background", element) });
                    foundHp = true;
                }
            if (!foundHp) presentationHudRectangles.failures.Add("HP background was not visible");
            Rect central = RecordHudRect("Central reticle/damage exclusion", ((MaskableGraphic)Read(awareness, "zoneDamage")).rectTransform);
            protectedRects.Add(new HudRectangle { name = "central reticle/damage exclusion", pixels = central });
            var rows = (RectTransform[])Read(awareness, "feedRows");
            for (int i = 0; i < rows.Length; i++)
            {
                if (!rows[i].gameObject.activeInHierarchy) continue;
                presentationHudRectangles.visibleFeedRows++;
                Rect row = RecordHudRect("Elimination feed row " + i, rows[i]);
                foreach (var obstacle in protectedRects)
                    VerifySeparated("Elimination row " + i + " overlaps " + obstacle.name, row, obstacle.pixels);
                protectedRects.Add(new HudRectangle { name = "elimination feed row " + i, pixels = row });
            }
            protectedRects.Add(new HudRectangle { name = "alive/zone status", pixels = statusRect });
            InspectCompassCaptureGeometry(protectedRects);
            InspectBadgeAndSoundCueGeometry(protectedRects);
            if (presentationHudRectangles.weaponControlCount != 7 || presentationHudRectangles.battleControlCount != 6 ||
                presentationHudRectangles.visibleFeedRows != 3)
                presentationHudRectangles.failures.Add("Expected seven weapon controls, six battle controls and three actual visible elimination rows");
            presentationHudRectangles.passed = presentationHudRectangles.failures.Count == 0;
            File.WriteAllText(Path.Combine(folder, "presentation-hud-rectangles.json"), JsonUtility.ToJson(presentationHudRectangles, true));
        }

        [Serializable] private sealed class ScreenshotTimingEntry
        {
            public string file, requestedUtc, captureIssuedUtc, completeObservedUtc, fileLastWriteUtc;
            public int requestedFrame, captureIssuedFrame, completeObservedFrame;
            public float requestedUnscaledTime, captureIssuedUnscaledTime, completeObservedUnscaledTime;
            public long bytes;
            public bool completePng, nativeChecksVerified;
        }
        [Serializable] private sealed class ScreenshotTimingEvidence
        {
            public string sourceCommit, unity;
            public string scope = "Actual unique-file ScreenCapture request, actual API issuance and completed-file observation. " +
                "Pre-capture readiness and incomplete writes are separately bounded; a complete PNG is checked before rejecting a polling timeout. " +
                "The completion observation is not the GPU execution timestamp. Actual damage/pixel/geometry assertions remain unchanged.";
            public List<ScreenshotTimingEntry> entries = new List<ScreenshotTimingEntry>();
        }
        private static ScreenshotTimingEvidence screenshotTimingEvidence;

        private static void RecordPresentationScreenshotComplete(string path)
        {
            if (!PresentationOnly) return;
            if (screenshotTimingEvidence == null)
                screenshotTimingEvidence = new ScreenshotTimingEvidence {
                    sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded",
                    unity = Application.unityVersion
                };
            var file = new FileInfo(path);
            screenshotTimingEvidence.entries.Add(new ScreenshotTimingEntry {
                file = file.Name, bytes = file.Length, completePng = true,
                requestedFrame = screenshotRequestedFrame, requestedUnscaledTime = screenshotRequestedAt,
                requestedUtc = screenshotRequestUtc,
                captureIssuedFrame = screenshotCaptureIssuedFrame, captureIssuedUnscaledTime = screenshotCaptureIssuedAt,
                captureIssuedUtc = screenshotCaptureUtc,
                completeObservedFrame = Time.frameCount, completeObservedUnscaledTime = Time.unscaledTime,
                completeObservedUtc = DateTime.UtcNow.ToString("O"), fileLastWriteUtc = file.LastWriteTimeUtc.ToString("O")
            });
            WritePresentationScreenshotTiming();
        }

        private static void ConfirmPresentationScreenshotVerified()
        {
            if (!PresentationOnly) return;
            Require(screenshotTimingEvidence != null && screenshotTimingEvidence.entries.Count > 0,
                "NATIVE_SCREENSHOT_TIMING_ENTRY_MISSING");
            screenshotTimingEvidence.entries[screenshotTimingEvidence.entries.Count - 1].nativeChecksVerified = true;
            WritePresentationScreenshotTiming();
        }

        private static void WritePresentationScreenshotTiming()
        {
            File.WriteAllText(Path.Combine(folder, "presentation-screenshot-timing.json"),
                JsonUtility.ToJson(screenshotTimingEvidence, true));
        }

        private static void WriteDamageCaptureEvidence()
        {
            if (presentationDamageEvidence != null)
                File.WriteAllText(Path.Combine(folder, "presentation-damage-frame.json"),
                    JsonUtility.ToJson(presentationDamageEvidence, true));
        }

        private static void CleanupPresentationDamageCapture()
        {
            RestorePresentationCompassFixture();
            AarisNativePresentationIsolation.BeforeGameCameraRender -= PresentationCaptureBeforeRender;
            if (presentationDamageFrame != null)
            {
                presentationDamageFrame.enabled = false;
                AarisPlayerActionEdgeProbe.FrameUpdate = null;
                AarisPlayerActionEdgeProbe.FrameLateUpdate = null;
                Object.DestroyImmediate(presentationDamageFrame.gameObject);
                presentationDamageFrame = null;
            }
            presentationFrameApplied = false;
        }

        [Serializable] private sealed class CompassMarkerGeometryEvidence
        {
            public string identity;
            public Vector3 position;
            public float cameraRelativeBearing, expectedClampedX, actualClampedX;
            public bool cachedLabelRight;
            public Vector2 labelOffset;
            public Rect icon, label;
        }

        [Serializable] private sealed class CompassCaptureEvidence
        {
            public string scope = "Explicit synthetic UI-marker fixture: natural post-LateUpdate observations first verify " +
                "stable label sides across heading epsilon and one deadband crossing, then public HUD markers are published " +
                "at camera-relative +135/+160 degrees for the existing final image. The real safe-zone and airdrop world state, " +
                "timing, actors and camera are unchanged. Production LateUpdate computes every observed layout.";
            public int setupFrame, observedFrame, activeTicks;
            public Vector3 listenerPosition, cameraForward;
            public float heading, pixelsPerDegree, labelSideDeadband;
            public bool split, positionsRetained, bearingMappingVerified, allGraphicsSeparated, restored, preparationComplete;
            public bool savedHasZone, savedHasAirdrop;
            public Vector3 savedZonePosition, savedAirdropPosition;
            public Rect reservedBand;
            public List<CompassMarkerGeometryEvidence> markers = new List<CompassMarkerGeometryEvidence>();
            public List<CompassPreparationObservation> preparation;
        }

        [Serializable] private sealed class CompassPreparationObservation
        {
            public int phase, publishedFrame, observedFrame;
            public string stage;
            public float heading, labelSideDeadband, zoneBearing, dropBearing, zoneX, dropX;
            public bool split, zoneRight, dropRight;
            public Vector2 zoneLabelOffset, dropLabelOffset;
        }

        private static bool presentationCompassFixtureActive, presentationCompassSavedZone, presentationCompassSavedDrop;
        private static AarisTacticalAwareness presentationCompassOwner;
        private static Vector3 presentationCompassSavedZonePosition, presentationCompassSavedDropPosition;
        private static Vector3 presentationCompassZonePosition, presentationCompassDropPosition;
        private static int presentationCompassSetupFrame;
        private static int presentationCompassPreparationPhase, presentationCompassPublishedPhase, presentationCompassPublishedFrame;
        private static float presentationCompassPreparationStarted;
        private static List<CompassPreparationObservation> presentationCompassPreparation;
        private static CompassPreparationObservation presentationCompassNegative;

        private static void BeginPresentationCompassFixture()
        {
            Require(PresentationOnly && awareness != null && !presentationCompassFixtureActive,
                "SYNTHETIC_COMPASS_FIXTURE_REQUIRES_ONE_ISOLATED_OWNER");
            presentationCompassOwner = awareness;
            presentationCompassSavedZone = (bool)Read(awareness, "hasZone");
            presentationCompassSavedDrop = (bool)Read(awareness, "hasAirdrop");
            presentationCompassSavedZonePosition = (Vector3)Read(awareness, "zonePosition");
            presentationCompassSavedDropPosition = (Vector3)Read(awareness, "airdropPosition");
            presentationCompassFixtureActive = true;
            presentationCompassPreparationPhase = 1;
            presentationCompassPublishedPhase = 0;
            presentationCompassPreparationStarted = Time.realtimeSinceStartup;
            presentationCompassPreparation = new List<CompassPreparationObservation>(4);
            presentationCompassNegative = null;
        }

        private static void PublishPresentationCompassBearings(float zoneBearing, float dropBearing, bool showDrop)
        {
            Camera camera = motor.AimCamera;
            Vector3 forward = camera != null ? camera.transform.forward : motor.transform.forward;
            forward.y = 0f;
            Require(forward.sqrMagnitude > .01f, "SYNTHETIC_COMPASS_CAMERA_HAS_NO_HORIZONTAL_BEARING");
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 here = motor.transform.position;
            presentationCompassZonePosition = here + (forward * Mathf.Cos(zoneBearing * Mathf.Deg2Rad) +
                right * Mathf.Sin(zoneBearing * Mathf.Deg2Rad)) * 90f;
            presentationCompassDropPosition = here + (forward * Mathf.Cos(dropBearing * Mathf.Deg2Rad) +
                right * Mathf.Sin(dropBearing * Mathf.Deg2Rad)) * 110f;
            AarisTacticalAwareness.PublishSafeZone(presentationCompassZonePosition, 1f);
            AarisTacticalAwareness.PublishAirdrop(presentationCompassDropPosition, showDrop);
            presentationCompassPublishedPhase = presentationCompassPreparationPhase;
            presentationCompassPublishedFrame = Time.frameCount;
        }

        private static bool TryPreparePresentationCompassFixture()
        {
            if (!presentationCompassFixtureActive) BeginPresentationCompassFixture();
            Require(Time.realtimeSinceStartup - presentationCompassPreparationStarted < 15f,
                "NATIVE_COMPASS_PREPARATION_EXCEEDED_READINESS_BOUND_PHASE_" + presentationCompassPreparationPhase);
            if (presentationCompassPreparationPhase == 5)
            {
                if (Time.unscaledTime < (float)Read(awareness, "nextSoundAt")) return false;
                PublishPresentationCompassBearings(135f, 160f, true);
                presentationCompassSetupFrame = Time.frameCount;
                return true;
            }
            if (presentationCompassPreparationPhase == 4)
            {
                float scale = (float)Read(awareness, "compassPixelsPerDegree");
                float deadband = (float)Read(awareness, "compassLabelSideDeadband");
                Require(scale > 0f && deadband > 0f, "NATIVE_COMPASS_ADAPTIVE_SCALE_NOT_READY");
                PublishPresentationCompassBearings((deadband + 2f) / scale, (deadband + 3f) / scale, true);
            }
            else
            {
                float sign = presentationCompassPreparationPhase == 3 ? 1f : -1f;
                // Re-publish in ordinary Update while the native12Hz HUD cadence
                // catches up. The director's world state is never modified.
                PublishPresentationCompassBearings(sign * .1f, sign * .2f, presentationCompassPreparationPhase != 1);
            }
            return false;
        }

        private static void ObservePresentationCompassPreparation()
        {
            // Called by the existing actual Game-camera callback after the real
            // production LateUpdate. No private HUD method or timer is invoked.
            if (!presentationCompassFixtureActive || presentationCompassPreparationPhase >= 5 ||
                presentationCompassPublishedPhase != presentationCompassPreparationPhase) return;
            var zoneIcon = (Image)Read(awareness, "zoneMarker");
            var dropIcon = (Image)Read(awareness, "airdropMarker");
            bool split = (bool)Read(awareness, "compassMarkersSeparated");
            if (presentationCompassPreparationPhase == 1)
            {
                if (split || dropIcon.gameObject.activeInHierarchy || (bool)Read(awareness, "hasAirdrop")) return;
                presentationCompassPreparation.Add(new CompassPreparationObservation {
                    phase = 1, stage = "DROP hidden; production split state cleared",
                    publishedFrame = presentationCompassPublishedFrame, observedFrame = Time.frameCount, split = split
                });
                presentationCompassPreparationPhase = 2;
                return;
            }
            if (!zoneIcon.gameObject.activeInHierarchy || !dropIcon.gameObject.activeInHierarchy) return;
            if (!(bool)Read(awareness, "hasZone") || !(bool)Read(awareness, "hasAirdrop") ||
                ((Vector3)Read(awareness, "zonePosition") - presentationCompassZonePosition).sqrMagnitude >= .000001f ||
                ((Vector3)Read(awareness, "airdropPosition") - presentationCompassDropPosition).sqrMagnitude >= .000001f) return;
            Camera camera = motor.AimCamera;
            Vector3 forward = camera != null ? camera.transform.forward : motor.transform.forward;
            float heading = Mathf.Repeat(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, 360f);
            Vector3 zoneDelta = presentationCompassZonePosition - motor.transform.position;
            Vector3 dropDelta = presentationCompassDropPosition - motor.transform.position;
            float zoneBearing = Mathf.DeltaAngle(heading, Mathf.Atan2(zoneDelta.x, zoneDelta.z) * Mathf.Rad2Deg);
            float dropBearing = Mathf.DeltaAngle(heading, Mathf.Atan2(dropDelta.x, dropDelta.z) * Mathf.Rad2Deg);
            float scale = (float)Read(awareness, "compassPixelsPerDegree");
            float deadband = (float)Read(awareness, "compassLabelSideDeadband");
            float zoneX = zoneIcon.rectTransform.anchoredPosition.x;
            float dropX = dropIcon.rectTransform.anchoredPosition.x;
            if (Mathf.Abs(zoneX - Mathf.Clamp(zoneBearing, -89f, 89f) * scale) > .025f ||
                Mathf.Abs(dropX - Mathf.Clamp(dropBearing, -89f, 89f) * scale) > .025f) return;
            var observation = new CompassPreparationObservation {
                phase = presentationCompassPreparationPhase, publishedFrame = presentationCompassPublishedFrame,
                observedFrame = Time.frameCount, heading = heading, labelSideDeadband = deadband,
                zoneBearing = zoneBearing, dropBearing = dropBearing, zoneX = zoneX, dropX = dropX,
                split = split, zoneRight = (bool)Read(awareness, "zoneLabelRight"),
                dropRight = (bool)Read(awareness, "airdropLabelRight"),
                zoneLabelOffset = ((Text)Read(awareness, "zoneMarkerLabel")).rectTransform.anchoredPosition,
                dropLabelOffset = ((Text)Read(awareness, "airdropMarkerLabel")).rectTransform.anchoredPosition
            };
            Require(split, "NATIVE_NEAR_HEADING_MARKERS_DID_NOT_USE_SEPARATE_ROWS");
            if (observation.phase == 2)
            {
                if (zoneX >= -.025f || dropX >= -.025f || Mathf.Abs(zoneX) >= deadband || Mathf.Abs(dropX) >= deadband) return;
                Require(observation.zoneRight && observation.dropRight && observation.zoneLabelOffset.x > 0f &&
                    observation.dropLabelOffset.x > 0f, "NATIVE_SPLIT_ENTRY_DID_NOT_INITIALIZE_INWARD_LABEL_SIDES");
                observation.stage = "Both markers just left of heading; split-entry side initialized";
                presentationCompassNegative = observation;
            }
            else if (observation.phase == 3)
            {
                if (zoneX <= .025f || dropX <= .025f || zoneX >= deadband || dropX >= deadband) return;
                Require(presentationCompassNegative != null && observation.zoneRight == presentationCompassNegative.zoneRight &&
                    observation.dropRight == presentationCompassNegative.dropRight &&
                    (observation.zoneLabelOffset - presentationCompassNegative.zoneLabelOffset).sqrMagnitude < .000001f &&
                    (observation.dropLabelOffset - presentationCompassNegative.dropLabelOffset).sqrMagnitude < .000001f,
                    "NATIVE_COMPASS_LABEL_JUMPED_ACROSS_HEADING_INSIDE_DEADBAND");
                observation.stage = "Both markers just right of heading; cached sides and offsets unchanged";
            }
            else
            {
                if (zoneX <= deadband || dropX <= deadband) return;
                Require(!observation.zoneRight && !observation.dropRight && observation.zoneLabelOffset.x < 0f &&
                    observation.dropLabelOffset.x < 0f, "NATIVE_COMPASS_LABEL_DID_NOT_SWITCH_INWARD_BEYOND_DEADBAND");
                observation.stage = "Both markers crossed positive deadband; labels switched inward";
            }
            presentationCompassPreparation.Add(observation);
            presentationCompassPreparationPhase++;
        }

        private static void InspectCompassCaptureGeometry(List<HudRectangle> protectedRects)
        {
            Require(presentationCompassFixtureActive && presentationCompassOwner == awareness,
                "NATIVE_COMPASS_CAPTURE_HAS_NO_SYNTHETIC_MARKER_FIXTURE");
            int failuresBefore = presentationHudRectangles.failures.Count;
            var compass = (RectTransform)Read(awareness, "compassRoot");
            Camera camera = motor.AimCamera;
            Vector3 forward = camera != null ? camera.transform.forward : motor.transform.forward;
            float heading = Mathf.Repeat(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, 360f);
            float scale = (float)Read(awareness, "compassPixelsPerDegree");
            var proof = new CompassCaptureEvidence {
                setupFrame = presentationCompassSetupFrame, observedFrame = Time.frameCount,
                listenerPosition = motor.transform.position, cameraForward = forward, heading = heading,
                pixelsPerDegree = scale, labelSideDeadband = (float)Read(awareness, "compassLabelSideDeadband"),
                split = (bool)Read(awareness, "compassMarkersSeparated"), reservedBand = ScreenBounds(compass),
                savedHasZone = presentationCompassSavedZone, savedHasAirdrop = presentationCompassSavedDrop,
                savedZonePosition = presentationCompassSavedZonePosition, savedAirdropPosition = presentationCompassSavedDropPosition,
                positionsRetained = (bool)Read(awareness, "hasZone") && (bool)Read(awareness, "hasAirdrop") &&
                    ((Vector3)Read(awareness, "zonePosition") - presentationCompassZonePosition).sqrMagnitude < .000001f &&
                    ((Vector3)Read(awareness, "airdropPosition") - presentationCompassDropPosition).sqrMagnitude < .000001f,
                bearingMappingVerified = scale > 0f && !float.IsNaN(scale) && !float.IsInfinity(scale),
                preparation = presentationCompassPreparation,
                preparationComplete = presentationCompassPreparationPhase == 5 && presentationCompassPreparation.Count == 4
            };
            presentationHudRectangles.compass = proof;
            if (!proof.positionsRetained || !proof.split || !proof.preparationComplete || proof.observedFrame != proof.setupFrame)
                presentationHudRectangles.failures.Add("Both synthetic same-edge markers were not laid out by the real capture-frame LateUpdate");

            var graphics = new List<HudRectangle>();
            var headingLabel = (Text)Read(awareness, "headingLabel");
            graphics.Add(new HudRectangle { name = "Compass heading", pixels = RecordHudRect("Compass heading", headingLabel.rectTransform) });
            foreach (var tick in (Text[])Read(awareness, "compassTicks"))
            {
                if (!tick.enabled || !tick.gameObject.activeInHierarchy) continue;
                proof.activeTicks++;
                float bearing;
                if (tick.text == "N") bearing = 0f;
                else if (tick.text == "E") bearing = 90f;
                else if (tick.text == "S") bearing = 180f;
                else if (tick.text == "W") bearing = 270f;
                else if (!float.TryParse(tick.text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out bearing))
                {
                    proof.bearingMappingVerified = false;
                    bearing = 0f;
                }
                if (Mathf.Abs(tick.rectTransform.anchoredPosition.x - Mathf.DeltaAngle(heading, bearing) * scale) > .05f)
                    proof.bearingMappingVerified = false;
                graphics.Add(new HudRectangle { name = "Compass bearing " + tick.text,
                    pixels = RecordHudRect("Compass bearing " + tick.text, tick.rectTransform) });
            }
            for (int i = 0; i < 2; i++)
            {
                bool zone = i == 0;
                string identity = zone ? "ZONE" : "DROP";
                var icon = (Image)Read(awareness, zone ? "zoneMarker" : "airdropMarker");
                var label = (Text)Read(awareness, zone ? "zoneMarkerLabel" : "airdropMarkerLabel");
                Vector3 position = zone ? presentationCompassZonePosition : presentationCompassDropPosition;
                Vector3 delta = position - motor.transform.position;
                float bearing = Mathf.DeltaAngle(heading, Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg);
                float expected = Mathf.Clamp(bearing, -89f, 89f) * scale;
                float actual = icon.rectTransform.anchoredPosition.x;
                if (!icon.enabled || !label.enabled || !icon.gameObject.activeInHierarchy ||
                    !label.gameObject.activeInHierarchy || label.text != identity || bearing <= 89f ||
                    Mathf.Abs(expected - actual) > .05f)
                    proof.bearingMappingVerified = false;
                Rect iconRect = RecordHudRect(identity + " compass icon", icon.rectTransform);
                Rect labelRect = RecordHudRect(identity + " compass label", label.rectTransform);
                graphics.Add(new HudRectangle { name = identity + " compass icon", pixels = iconRect });
                graphics.Add(new HudRectangle { name = identity + " compass label", pixels = labelRect });
                proof.markers.Add(new CompassMarkerGeometryEvidence {
                    identity = identity, position = position, cameraRelativeBearing = bearing,
                    expectedClampedX = expected, actualClampedX = actual,
                    cachedLabelRight = (bool)Read(awareness, zone ? "zoneLabelRight" : "airdropLabelRight"),
                    labelOffset = label.rectTransform.anchoredPosition, icon = iconRect, label = labelRect
                });
            }
            if (proof.activeTicks < 6 || proof.activeTicks > 7 || !proof.bearingMappingVerified ||
                Mathf.Abs(proof.markers[0].actualClampedX - proof.markers[1].actualClampedX) > .05f)
                presentationHudRectangles.failures.Add("Actual compass tick/marker bearings or explicit ZONE/DROP identity changed");
            for (int i = 0; i < graphics.Count; i++)
            {
                HudRectangle graphic = graphics[i];
                if (!ContainsScreenRect(Screen.safeArea, graphic.pixels) ||
                    graphic.pixels.xMin < proof.reservedBand.xMin - .25f || graphic.pixels.xMax > proof.reservedBand.xMax + .25f)
                    presentationHudRectangles.failures.Add(graphic.name + " exceeds the actual safe/reserved horizontal band");
                foreach (var obstacle in protectedRects)
                    VerifySeparated(graphic.name + " overlaps " + obstacle.name, graphic.pixels, obstacle.pixels);
                for (int j = i + 1; j < graphics.Count; j++)
                    VerifySeparated(graphic.name + " overlaps " + graphics[j].name, graphic.pixels, graphics[j].pixels);
            }
            proof.allGraphicsSeparated = presentationHudRectangles.failures.Count == failuresBefore;
            protectedRects.AddRange(graphics);
        }

        private static void RestorePresentationCompassFixture()
        {
            if (!presentationCompassFixtureActive) return;
            Require(presentationCompassOwner != null &&
                ReferenceEquals(Read(typeof(AarisTacticalAwareness), "instance"), presentationCompassOwner),
                "SYNTHETIC_COMPASS_OWNER_CHANGED_BEFORE_RESTORE");
            // Inactive publications preserve the last stored position, so first
            // restore each saved position, then restore its saved visibility.
            AarisTacticalAwareness.PublishSafeZone(presentationCompassSavedZonePosition, 1f);
            AarisTacticalAwareness.PublishSafeZone(presentationCompassSavedZonePosition, presentationCompassSavedZone ? 1f : 0f);
            AarisTacticalAwareness.PublishAirdrop(presentationCompassSavedDropPosition, true);
            AarisTacticalAwareness.PublishAirdrop(presentationCompassSavedDropPosition, presentationCompassSavedDrop);
            bool restored = (bool)Read(presentationCompassOwner, "hasZone") == presentationCompassSavedZone &&
                (bool)Read(presentationCompassOwner, "hasAirdrop") == presentationCompassSavedDrop &&
                (Vector3)Read(presentationCompassOwner, "zonePosition") == presentationCompassSavedZonePosition &&
                (Vector3)Read(presentationCompassOwner, "airdropPosition") == presentationCompassSavedDropPosition;
            presentationCompassFixtureActive = false;
            presentationCompassOwner = null;
            presentationCompassPreparationPhase = presentationCompassPublishedPhase = 0;
            if (presentationHudRectangles != null && presentationHudRectangles.compass != null)
            {
                presentationHudRectangles.compass.restored = restored;
                File.WriteAllText(Path.Combine(folder, "presentation-hud-rectangles.json"), JsonUtility.ToJson(presentationHudRectangles, true));
            }
            Require(restored, "SYNTHETIC_COMPASS_PUBLIC_MARKER_STATE_NOT_RESTORED");
        }
    }
}
#endif
