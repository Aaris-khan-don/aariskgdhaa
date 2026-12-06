#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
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
            public float damageTime, captureTime, captureUnscaledTime, healthAfterDamage, ringAlpha;
            public bool ringActive, realPngReadbackVerified;
            public int realRivalDeaths, playerEliminationsBefore, playerEliminationsAfter;
            public Vector2 centre;
            public float innerPixelRadius, outerPixelRadius;
            public float[] directionalAlpha = new float[4], directionalAngle = new float[4];
        }

        [Serializable] private sealed class CharacterCaptureFrame
        {
            public string file, dropPhase, telemetryText;
            public int frame, telemetryAltitude, telemetrySpeedKmh;
            public float time, unscaledTime;
            public bool hasWorkingHumanoid, presentationPaused, importedVisualActive;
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
        private static HudRectangleEvidence presentationHudRectangles;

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

        private static bool ReadyForPresentationFrameInput()
        {
            if (presentationFrameName != "tactical-sound-and-damage-hud") return true;
            var weaponHud = Object.FindFirstObjectByType<AarisWeaponHUD>();
            if (weaponHud == null) return false;
            var hint = Read(weaponHud, "nearbyGunHint") as Text;
            if (hint == null || !hint.enabled || !hint.gameObject.activeInHierarchy || string.IsNullOrEmpty(hint.text)) return false;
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
            if (presentationFrameName == "tactical-sound-and-damage-hud") ApplyFreshPresentationDamage();
            presentationFrameApplied = true;
        }

        private static void PresentationCaptureBeforeRender()
        {
            // This is the real Game camera callback after all ordinary
            // MonoBehaviour LateUpdate calls, including awareness order950.
            // The existing Editor-only input probe executes at order300.
            if (!presentationFrameApplied || presentationDamageFrame == null) return;
            if (!CapturePresentationFrame()) return;
            presentationDamageFrame.enabled = false;
            AarisPlayerActionEdgeProbe.FrameUpdate = null;
            AarisNativePresentationIsolation.BeforeGameCameraRender -= PresentationCaptureBeforeRender;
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
                presentationPaused = (bool)Read(visual, "presentationPaused"),
                importedVisualActive = imported != null && imported.activeInHierarchy,
                playerRenderers = DescribePhotoRenderers(motor.gameObject, null)
            });
            File.WriteAllText(Path.Combine(folder, "presentation-character-frames.json"), JsonUtility.ToJson(presentationCharacterFrames, true));
            Canvas.ForceUpdateCanvases();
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
            damageActor.transform.position = here + Vector3.right * 10f;
            health.ApplyHitDamage(2f, damageActor, false);
            health.ApplyExplosionDamage(2f, damageActor, here + Vector3.left * 7f);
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
            for (int i = 0; i < arcs.Length; i++)
            {
                var arc = (MaskableGraphic)arcs.GetValue(i);
                presentationDamageEvidence.directionalAlpha[i] = arc.color.a;
                presentationDamageEvidence.directionalAngle[i] = arc.rectTransform.localEulerAngles.z;
                if (arc.gameObject.activeInHierarchy && arc.color.a > .6f)
                    presentationDamageEvidence.activeDirectionalArcs++;
            }
            presentationDamageEvidence.ringActive = ring.gameObject.activeInHierarchy;
            presentationDamageEvidence.ringAlpha = ring.color.a;
            Rect bounds = ScreenBounds(ring.rectTransform);
            presentationDamageEvidence.centre = bounds.center;
            presentationDamageEvidence.innerPixelRadius = Mathf.Max(1f, bounds.width * .5f - 22f);
            presentationDamageEvidence.outerPixelRadius = bounds.width * .5f + 8f;
            presentationDamageEvidence.captureFrame = Time.frameCount;
            presentationDamageEvidence.captureTime = Time.time;
            presentationDamageEvidence.captureUnscaledTime = Time.unscaledTime;
            Canvas.ForceUpdateCanvases();
            WriteDamageCaptureEvidence();
            ScreenCapture.CaptureScreenshot(pendingScreenshot);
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
                bool valid = red >= 120 && presentationDamageEvidence.activeDirectionalArcs >= 2 &&
                    presentationDamageEvidence.ringActive && presentationDamageEvidence.ringAlpha > .4f &&
                    presentationDamageEvidence.captureFrame == presentationDamageEvidence.damageFrame;
                presentationDamageEvidence.realPngReadbackVerified = valid;
                presentationDamageEvidence.result = valid ? "PASS" : "FAIL";
                WriteDamageCaptureEvidence();
                Check(presentationHudRectangles != null && presentationHudRectangles.passed,
                    "Actual populated HUD rectangles keep discovery, status and all three elimination rows clear of controls",
                    presentationHudRectangles == null ? "missing native geometry" : string.Join("; ", presentationHudRectangles.failures));
                Check(presentationDamageEvidence.realRivalDeaths == 3 && presentationDamageEvidence.playerEliminationsAfter ==
                    presentationDamageEvidence.playerEliminationsBefore + 3,
                    "Native tactical image includes three real authoritative elimination confirmations");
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
            public int frame, visibleFeedRows, weaponControlCount, battleControlCount;
            public bool passed;
            public List<HudRectangle> rectangles = new List<HudRectangle>();
            public List<string> failures = new List<string>();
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

        private static void InspectLiveHudRectangles()
        {
            presentationHudRectangles = new HudRectangleEvidence {
                sourceCommit = Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_COMMIT") ?? "unrecorded",
                unity = Application.unityVersion, frame = Time.frameCount
            };
            var weaponHud = Object.FindFirstObjectByType<AarisWeaponHUD>();
            var battleHud = Object.FindFirstObjectByType<AarisBattleHUD>();
            Require(weaponHud != null && battleHud != null, "NATIVE_CONTROL_HUDS_MISSING");
            var hint = (Text)Read(weaponHud, "nearbyGunHint");
            var status = (Text)Read(director, "status");
            presentationHudRectangles.nearbyHint = hint.text;
            presentationHudRectangles.status = status.text;
            if (!hint.enabled || !hint.gameObject.activeInHierarchy || string.IsNullOrEmpty(hint.text))
                presentationHudRectangles.failures.Add("Actual nearby discovery hint was not populated");
            if (!status.enabled || !status.gameObject.activeInHierarchy || string.IsNullOrEmpty(status.text) || status.text.Contains("\n"))
                presentationHudRectangles.failures.Add("Actual alive/zone status was not a visible single line");
            Rect hintRect = RecordHudRect("Nearby discovery hint", hint.rectTransform);
            Rect statusRect = RecordHudRect("Alive and zone status", status.rectTransform);
            var compass = (RectTransform)Read(awareness, "compassRoot");
            VerifySeparated("Nearby discovery hint overlaps compass", hintRect, RecordHudRect("Compass", compass));
            foreach (var label in compass.GetComponentsInChildren<Text>(false))
                VerifySeparated("Nearby discovery hint overlaps compass label " + label.name, hintRect,
                    RecordHudRect("Compass label " + label.name, label.rectTransform));

            var protectedRects = new List<HudRectangle>();
            foreach (var control in (List<RectTransform>)Read(weaponHud, "hitRects"))
            {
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
            foreach (string field in new[] { "medicalText", "helmetText", "wallLabel", "grenadeLabel" })
            {
                var label = (Text)Read(tactical, field);
                Rect rectangle = RecordHudRect(field, (RectTransform)label.transform.parent);
                protectedRects.Add(new HudRectangle { name = field, pixels = rectangle });
            }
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
            }
            if (presentationHudRectangles.weaponControlCount != 6 || presentationHudRectangles.battleControlCount != 5 ||
                presentationHudRectangles.visibleFeedRows != 3)
                presentationHudRectangles.failures.Add("Expected six weapon controls, five battle controls and three actual visible elimination rows");
            presentationHudRectangles.passed = presentationHudRectangles.failures.Count == 0;
            File.WriteAllText(Path.Combine(folder, "presentation-hud-rectangles.json"), JsonUtility.ToJson(presentationHudRectangles, true));
        }

        private static void WriteDamageCaptureEvidence()
        {
            if (presentationDamageEvidence != null)
                File.WriteAllText(Path.Combine(folder, "presentation-damage-frame.json"),
                    JsonUtility.ToJson(presentationDamageEvidence, true));
        }

        private static void CleanupPresentationDamageCapture()
        {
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

    }
}
#endif
