#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private static readonly bool MapHudRequested =
            Environment.GetEnvironmentVariable("AARIS_MAP_HUD_QA") == "1";
        private static readonly bool MapHudOnly = MapHudRequested &&
            Environment.GetEnvironmentVariable("AARIS_MAP_HUD_ONLY") == "1";
        // A wide compact HUD probe must retain the normal landing/combat
        // sequence, without switching the session to the map-only fixture.
        private static readonly int LandscapeWidth =
            (MapHudRequested || Environment.GetEnvironmentVariable("AARIS_COMPACT_HUD_QA") == "1") &&
            Environment.GetEnvironmentVariable("AARIS_MAP_HUD_WIDE") == "1" ? 1600 : 1280;
        private static int mapHudStep;
        private static int firstMapReliefId;
        private static RawImage mapAtlas;
        private static Button mapClose, bagClose;
        private static AarisVehicleSession hudDriver;
        private static AarisVehicleMotor hudCar;
        private static bool capturedRestartHud;

        private static readonly bool HuntRequested =
            Environment.GetEnvironmentVariable("AARIS_HUNT_QA") == "1";
        private static int huntStep;
        private static bool advanceHunt;
        private static Vector3 firstHuntPoint;
        private static Component firstHuntActor;

        // Full scene, ordinary spawn waves and live renderers. Only the
        // damage events are injected, through the normal health component.
        private static void HuntRound()
        {
            if (advanceHunt)
            {
                advanceHunt = false;
                var actor = (Component)Read(director, "bounty");
                actor.GetComponent<AarisOfflineHealth>().ApplyHitDamage(10000f, motor.gameObject, false);
                Require(director.TryGetBounty(out _, out int locked) && locked == huntStep - 1, "RELOCK_NOT_SYNCHRONOUS");
                return;
            }
            Require(Time.time - phaseStarted < 125f, "HUNT_POPULATION_OR_MOVEMENT_TIMEOUT");
            if (huntStep == 0)
            {
                Require(!matchEnd.IsFinished, "EARLY_RESULT");
                if (!(bool)Read(director, "spawnComplete")) return;
                Check((int)Read(director, "spawnedRivals") == 100 && (int)Read(director, "activeRivals") == 100 &&
                    director.TryGetBounty(out firstHuntPoint, out int initial) && initial == 1,
                    "Full live roster and first target on landing " + report.matchesObserved);
                firstHuntActor = (Component)Read(director, "bounty");
                Require(firstHuntActor != null, "NO_FIRST_TARGET");
                huntStep++;
                RequestScreenshot("map-hud-hunt-" + report.matchesObserved + "-first");
                return;
            }
            if (huntStep == 1)
            {
                if ((firstHuntActor.transform.position - firstHuntPoint).sqrMagnitude < .04f) return;
                Require(director.TryGetBounty(out Vector3 live, out int index) && index == 1 &&
                    live == firstHuntActor.transform.position, "LOCK_DID_NOT_FOLLOW_PATROL");
                var pin = (Image)Read(awareness, "radarBounty");
                var marker = (Image)Read(awareness, "bountyMarker");
                var label = (Text)Read(awareness, "bountyMarkerLabel");
                Check(pin.isActiveAndEnabled && marker.isActiveAndEnabled && label.text ==
                    Mathf.RoundToInt(Vector3.Distance(live, motor.transform.position)) + "m",
                    "Moving target, minimap and live distance agree");
                ((RectTransform)Read(awareness, "mapButton")).GetComponent<Button>().onClick.Invoke();
                Require(MapBlocksInput(), "MAP_NOT_OPEN");
                huntStep++;
                return;
            }
            if (huntStep < 5)
            {
                int expected = huntStep - 1;
                Require(director.TryGetBounty(out Vector3 at, out int number) && number == expected, "WRONG_LOCK_" + expected);
                var pin = (Image)Read(awareness, "overviewBounty");
                if (!pin.isActiveAndEnabled) return;
                Vector2 projected = (Vector2)Call(awareness, "OverviewPosition", at);
                Check(Vector2.Distance(pin.rectTransform.anchoredPosition, projected) < 1f,
                    "Full map marker matches actor " + expected, $"pin={pin.rectTransform.anchoredPosition} actor={projected}");
                if (expected == 1)
                {
                    var roster = (Array)Read(director, "rivals");
                    var other = (Component)roster.GetValue(0);
                    if (other == firstHuntActor) other = (Component)roster.GetValue(1);
                    other.GetComponent<AarisOfflineHealth>().ApplyHitDamage(10000f, motor.gameObject, false);
                    Check((Component)Read(director, "bounty") == firstHuntActor &&
                        (int)Read(director, "playerEliminations") == 1, "Off-target score preserves the lock");
                }
                advanceHunt = expected < 3;
                RequestScreenshot("map-hud-hunt-" + report.matchesObserved + "-target-" + expected);
                huntStep++;
                return;
            }
            if (huntStep == 5)
            {
                firstHuntActor = null;
                ((RectTransform)Read(awareness, "mapPage")).Find("CLOSE").GetComponent<Button>().onClick.Invoke();
                if (report.matchesObserved == 3)
                {
                    Check(report.completedRestarts == 2 && launchLoads >= 2 && worldLoads >= 3 && worldUnloads >= 2,
                        "Three real rosters through two Play Again round trips");
                    Finish(true, "");
                }
                else phase = 13;
            }
        }

        private static void MapHud()
        {
            if (HuntRequested) { HuntRound(); return; }
            if (mapHudStep == 0 && MobileHudRequested && !RunMobileHudActions()) return;
            var relief = (MaskableGraphic)Read(awareness, "minimap");
            if (mapHudStep == 0)
            {
                bool mapReady = (bool)Read(relief, "HasTerrain"), targetReady = director.TryGetBounty(out _, out _);
                if (!mapReady || !targetReady)
                {
                    if (Time.time - phaseStarted >= 55f)
                        Require(false, "MAP_HUD_NOT_READY_AFTER_TOUCHDOWN terrain=" + mapReady + " target=" + targetReady);
                    return;
                }
                Rect world = (Rect)Read(relief, "WorldBounds");
                Check(world == Rect.MinMaxRect(-1000f, -1000f, 1000f, 1000f),
                    "Map bounds match the four 1 km native terrain tiles");
                firstMapReliefId = relief.mainTexture.GetInstanceID();
                VerifyMinimapCoordinates();
                CheckMapControls();
                if (PresentationOnly) RefreshPresentationVisuals();
                motor.SetEditorLocomotionQAInput(Vector2.up);
                mapHudStep = 1;
                phaseStarted = Time.time;
                return;
            }
            if (mapHudStep == 1)
            {
                if (Time.time - phaseStarted < .35f) return;
                Check(((Vector3)Read(motor, "horizontalVelocity")).sqrMagnitude > .01f,
                    "Ground HUD follows native player movement");
                RequestScreenshot("map-hud-running");
                mapHudStep = 2;
                return;
            }
            if (mapHudStep == 2)
            {
                motor.SetEditorLocomotionQAInput(Vector2.zero);
                if (!inventory.HasGun)
                {
                    var rifle = AarisWeaponCatalog.Get("AssaultRifle");
                    Require(rifle != null && rifle.Valid && inventory.TryPickup(new AarisWeaponState(rifle, 0xA4915u), out _),
                        "MAP_HUD_FIREARM_FIXTURE_FAILED");
                }
                inventory.ToggleAim();
                Check(inventory.Aiming, "Native ADS accepts input before opening the map");
                battle.SetFireHeld(true);
                RequestScreenshot("map-hud-ads-fire");
                mapHudStep = 3;
                return;
            }
            if (mapHudStep == 3)
            {
                var open = (RectTransform)Read(awareness, "mapButton");
                open.GetComponent<Button>().onClick.Invoke();
                Check(MapBlocksInput() && !inventory.Aiming && !battle.FireHeld &&
                    !(bool)Read(battle, "semiShotQueued"),
                    "Map takes touch authority and cancels ADS, Fire and buffered shots");
                int magazine = inventory.Current.Magazine;
                battle.SetFireHeld(true);
                inventory.ToggleAim();
                Check(inventory.Current.Magazine == magazine && !battle.FireHeld && !inventory.Aiming,
                    "Gameplay callbacks cannot fire or scope while the map is open");
                mapHudStep = 4;
                return;
            }
            if (mapHudStep == 4)
            {
                mapAtlas = (RawImage)Read(awareness, "overviewTerrain");
                if (mapAtlas.texture != relief.mainTexture) return;
                var mapPage = (RectTransform)Read(awareness, "mapPage");
                mapClose = mapPage.Find("CLOSE").GetComponent<Button>();
                Check(mapAtlas.rectTransform.rect.width == mapAtlas.rectTransform.rect.height,
                    "Overview uses the minimap texture with one metre scale on both axes");
                var marker = (Image)Read(awareness, "overviewBounty");
                Require(director.TryGetBounty(out Vector3 tracked, out int number), "MISSING_LIVE_TARGET");
                Vector2 expectedPin = (Vector2)Call(awareness, "OverviewPosition", tracked);
                Check(number > 0 && marker.gameObject.activeInHierarchy &&
                    (marker.rectTransform.anchoredPosition - expectedPin).sqrMagnitude < 1f,
                    "Live bounty agrees with the real actor on both overview axes");
                if (!HeadlessSimulation)
                {
                    Canvas.ForceUpdateCanvases();
                    Vector3 worldCenter = mapAtlas.rectTransform.TransformPoint(Vector3.zero);
                    var pointer = new PointerEventData(EventSystem.current) {
                        button = PointerEventData.InputButton.Left,
                        position = RectTransformUtility.WorldToScreenPoint(null, worldCenter)
                    };
                    ExecuteEvents.Execute(mapAtlas.gameObject, pointer, ExecuteEvents.pointerClickHandler);
                    var point = (Vector3)Read(awareness, "waypoint");
                    Check((bool)Read(awareness, "hasWaypoint") && Mathf.Abs(point.x) < 1f && Mathf.Abs(point.z) < 1f,
                        "Touching the map centre pins the real world origin");
                }
                RequestScreenshot("map-hud-full-target");
                mapHudStep = 5;
                return;
            }
            if (mapHudStep == 5)
            {
                mapClose.onClick.Invoke();
                Check(!MapBlocksInput(), "Close Map restores the normal input owner");
                inventory.ToggleAim();
                Check(inventory.Aiming, "Fresh ADS succeeds after closing the map");
                ((RectTransform)Read(awareness, "bagButton")).GetComponent<Button>().onClick.Invoke();
                var page = (RectTransform)Read(awareness, "bagPage");
                bagClose = page.Find("CLOSE").GetComponent<Button>();
                var slots = (Array)Read(awareness, "bagWeapons");
                object selected = slots.GetValue((int)Read(inventory, "SelectedSlot"));
                Check(MapBlocksInput() && !inventory.Aiming &&
                    ((Text)Read(selected, "magazine")).text == inventory.Current.Magazine.ToString() &&
                    ((Text)Read(selected, "reserve")).text == inventory.Current.Reserve.ToString() &&
                    ((Image)Read(selected, "silhouette")).sprite != null,
                    "Bag reads the same equipped gun and ammunition as the gameplay inventory");
                RequestScreenshot("map-hud-bag");
                mapHudStep = 6;
                return;
            }
            if (mapHudStep == 6)
            {
                bagClose.onClick.Invoke();
                health.ApplyDamage(Mathf.Max(0f, health.CurrentHealth - 30f), null);
                Check(!MapBlocksInput() && health.CurrentHealth <= health.MaximumHealth * .25f && !health.IsDead,
                    "Closing Bag restores input while the real HP value can enter the low-health state");
                RequestScreenshot("map-hud-low-hp");
                mapHudStep = 7;
                return;
            }
            if (MapHudOnly && (MobileHudRequested ? RunMobileVehicle() : MapHudVehicle())) return;
            health.RestoreHealth(health.MaximumHealth);
            AarisTacticalAwareness.ResetForNewMatch();
            Check(!MapBlocksInput() && !(bool)Read(awareness, "hasWaypoint") &&
                AarisTacticalAwareness.LiveSoundCount == 0, "Match reset clears panels, pins and sound contacts");
            phaseStarted = Time.time;
            phase = MapHudOnly ? 13 : 4;
        }

        private static bool MapHudVehicle()
        {
            if (mapHudStep == 7)
            {
                health.RestoreHealth(health.MaximumHealth);
                BuildMovementFixture();
                // Keep the wheel and walking tests above authored roofs and
                // trees. Flight and the native island remain loaded below.
                Vector3 clearance = Vector3.up * 65f;
                fixture.transform.position += clearance;
                movementOrigin += clearance;
                PlacePlayer(movementOrigin + new Vector3(-12f, .08f, 8f));
                hudDriver = motor.GetComponent<AarisVehicleSession>();
                Require(hudDriver != null, "NATIVE_DRIVE_SESSION_MISSING");
                var car = new GameObject("QA HUD four-wheel vehicle", typeof(Rigidbody));
                car.transform.SetParent(fixture.transform, true);
                car.transform.SetPositionAndRotation(movementOrigin + new Vector3(-10f, .75f, 8f), Quaternion.identity);
                hudCar = car.AddComponent<AarisVehicleMotor>();
                hudCar.Configure("qa_map_hud", 20f, 1250f);
                phaseStarted = Time.time;
                mapHudStep = 8;
                return true;
            }
            if (mapHudStep == 8)
            {
                Require(Time.time - phaseStarted < 8f, "HUD_VEHICLE_WHEELS_DID_NOT_SETTLE");
                if (!hudCar.IsSafeToExit) return true;
                Vector3 carPosition = hudCar.transform.position;
                Vector3 right = hudCar.transform.right, forward = hudCar.transform.forward;
                Vector3[] approaches = { -right, right, -forward, forward };
                foreach (var approach in approaches)
                {
                    Vector3 beside = carPosition + approach * 2.2f;
                    if (!Physics.Raycast(beside + Vector3.up, Vector3.down, out RaycastHit ground, 3.5f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                        ground.collider.transform.IsChildOf(hudCar.transform)) continue;
                    PlacePlayer(ground.point + Vector3.up * .08f);
                    Set(hudDriver, "nearbyCar", hudCar);
                    if (hudDriver.TryEnterOrExit()) break;
                }
                Check(hudDriver.DrivenCar == hudCar && !motor.enabled,
                    "Vehicle seating hands movement and HUD authority to the actual wheel motor",
                    "fixture position=" + carPosition + " actor=" + motor.transform.position);
                hudDriver.SetSteering(1f, 0f);
                phaseStarted = Time.time;
                mapHudStep = 9;
                return true;
            }
            if (mapHudStep == 9)
            {
                Require(Time.time - phaseStarted < 8f, "HUD_VEHICLE_DID_NOT_MOVE");
                if (hudCar.TotalSpeedMetresPerSecond < 1.5f) return true;
                var vehicleHud = Object.FindFirstObjectByType<AarisVehicleHUD>();
                if (vehicleHud == null || ((Text)Read(vehicleHud, "speedCaption")).text
                    .Equals("0", StringComparison.Ordinal)) return true;
                Check(((Image)Read(vehicleHud, "driveSymbol")).sprite != null &&
                    (bool)Read(vehicleHud, "exitMode") &&
                    ((GameObject)Read(vehicleHud, "speedPanel")).activeInHierarchy,
                    "Moving vehicle shows live speed and EXIT on the driving HUD");
                RequestScreenshot("map-hud-driving");
                mapHudStep = 10;
                return true;
            }
            if (mapHudStep == 10)
            {
                ((RectTransform)Read(awareness, "mapButton")).GetComponent<Button>().onClick.Invoke();
                Check(MapBlocksInput() && hudDriver.IsDriving && hudCar.ThrottleInput == 0f &&
                    (float)Read(hudDriver, "touchMove") == 0f,
                    "Map releases driving input while keeping the player seated");
                mapClose.onClick.Invoke();
                hudDriver.SetSteering(.2f, 0f);
                Check(!MapBlocksInput() && hudCar.ThrottleInput > 0f,
                    "Fresh steering works after exiting the map while seated");
                hudDriver.SetSteering(0f, 0f);
                phaseStarted = Time.time;
                mapHudStep = 11;
                return true;
            }
            Require(Time.time - phaseStarted < 15f, "HUD_VEHICLE_EXIT_DID_NOT_SETTLE");
            if (!hudCar.IsSafeToExit && Time.time - phaseStarted < 3f) return true;
            if (!hudDriver.TryEnterOrExit()) return true;
            Check(motor.enabled && !hudDriver.IsDriving, "Vehicle EXIT restores the walking HUD owner");
            PlacePlayer(naturalGroundPosition + Vector3.up * .1f);
            Object.Destroy(fixture);
            fixture = null;
            return false;
        }

        private static bool leavingMatch;

        private static void MapHudRestart()
        {
            if (!capturedRestartHud)
            {
                if (!AarisTacticalAwareness.IsVisible) return;
                Check(!MapBlocksInput() && !(bool)Read(awareness, "hasWaypoint") &&
                    !inventory.Aiming && !battle.FireHeld && !AudioListener.pause,
                    "Third match opens with fresh map, touch, aim and audio state");
                var relief = (MaskableGraphic)Read(awareness, "minimap");
                Check((bool)Read(relief, "HasTerrain") && relief.mainTexture.GetInstanceID() == firstMapReliefId,
                    "Immutable saved terrain is already visible on the third match's first ground HUD");
                capturedRestartHud = true;
                RequestScreenshot("map-hud-after-play-again");
                return;
            }
            if (!leavingMatch)
            {
                var map = ((RectTransform)Read(awareness, "mapButton")).GetComponent<Button>();
                var page = (RectTransform)Read(awareness, "mapPage");
                var prompt = (RectTransform)Read(awareness, "leavePage");
                var confirm = prompt.Find("Confirm leave").GetComponent<Button>();
                Tap(map);
                Call(awareness, "HandleBack");
                Check(!MapBlocksInput() && !prompt.gameObject.activeInHierarchy,
                    "Back closes the map without requesting an exit");
                Call(awareness, "HandleBack");
                Check(MapBlocksInput() && prompt.gameObject.activeInHierarchy && !matchEnd.IsFinished,
                    "Back during play requires confirmation");
                Call(awareness, "HandleBack");
                Check(!MapBlocksInput() && !prompt.gameObject.activeInHierarchy, "Back cancels the prompt");
                Tap(map);
                Tap(page.Find("Leave match").GetComponent<Button>());
                battle.SetFireHeld(true);
                inventory.ToggleAim();
                Check(MapBlocksInput() && !battle.FireHeld && !inventory.Aiming && Time.timeScale > 0f,
                    "Leave confirmation blocks combat input while the match stays live");
                Tap(prompt.Find("Stay").GetComponent<Button>());
                confirm.onClick.Invoke(); // Delayed pointer from the dismissed prompt.
                Check(!matchEnd.IsFinished && !MapBlocksInput() && !AudioListener.pause,
                    "Keep playing rejects a stale confirmation");
                Tap(map);
                Tap(page.Find("Leave match").GetComponent<Button>());
                Tap(confirm);
                confirm.onClick.Invoke();
                Check(matchEnd.IsFinished && Time.timeScale == 0f && AudioListener.pause && !health.IsDead &&
                    GameObject.Find("Defeat Screen") == null, "Confirmed departure ends the round without a death");
                leavingMatch = true;
                phaseStarted = Time.unscaledTime;
                return;
            }
            Require(Time.unscaledTime - phaseStarted < 60f, "LEAVE_MATCH_TIMEOUT");
            if (motor != null || GameObject.Find("Start match") == null) return;
            Check(launchLoads == 3 && worldUnloads == 3 && Time.timeScale > 0f && !AudioListener.pause,
                "A single confirmed departure restores the active lobby after the third match");
            Finish(true, "");
        }

        private static bool MapBlocksInput() =>
            (bool)Call(typeof(AarisTacticalAwareness), "BlocksPlayerInput", motor.transform);

        private static bool IsMapHudCapture(string path) =>
            Path.GetFileName(path).StartsWith("map-hud-", StringComparison.Ordinal) ||
            Path.GetFileName(path).StartsWith("mobile-hud-", StringComparison.Ordinal) ||
            Path.GetFileName(path) == "compact-match-hud.png";

        private static void VerifyMapHudPixels(string path)
        {
            var image = new Texture2D(2, 2, TextureFormat.RGB24, false);
            try
            {
                Require(ImageConversion.LoadImage(image, File.ReadAllBytes(path), false) &&
                    image.width == LandscapeWidth && image.height == 720, "MAP_HUD_CAPTURE_SIZE_OR_FORMAT");
                var pixels = image.GetPixels32();
                int cyan = 0, details = 0;
                Color32 corner = pixels[0];
                foreach (Color32 pixel in pixels)
                {
                    if (pixel.r < 8 && pixel.g > 247 && pixel.b > 247) cyan++;
                    if (Math.Abs(pixel.r - corner.r) + Math.Abs(pixel.g - corner.g) +
                        Math.Abs(pixel.b - corner.b) > 35) details++;
                }
                bool showsCar = Path.GetFileName(path) == "mobile-hud-drive.png";
                int maximumCyan = pixels.Length / (showsCar ? 100 : 10);
                Check(cyan < maximumCyan && details > pixels.Length / 100,
                    "Rendered HUD PNG contains visible UI without the Editor shader placeholder", Path.GetFileName(path));
            }
            finally { Object.DestroyImmediate(image); }
        }

        private static void CheckMapControls()
        {
            var hud = Object.FindFirstObjectByType<AarisBattleHUD>();
            var weaponHud = Object.FindFirstObjectByType<AarisWeaponHUD>();
            var actions = hud.GetComponentsInChildren<AarisHudButton>(true);
            Check(actions.Length == 6, "Two fire controls and four action controls are prebuilt");
            foreach (var action in actions)
            {
                var symbol = action.transform.Find("Symbol").GetComponent<Image>();
                Check(symbol.sprite != null && !symbol.raycastTarget &&
                    action.GetComponentInChildren<Text>(true) == null,
                    "An original sprite identifies the action and the parent owns its touch", action.name);
            }
            var floor = weaponHud.GetComponentInChildren<Canvas>().transform.Find("Safe Area/Ground loot");
            Check(floor != null && floor.GetComponent<Button>() != null &&
                floor.GetComponentsInChildren<Image>(true).Length == 3, "A pictogram and preview identify reachable loot");
            var labels = floor.GetComponentsInChildren<Text>(true);
            Check(labels.Length == 2 && Array.TrueForAll(labels, label => !label.raycastTarget) &&
                floor.Find("Item") != null && floor.Find("Action") != null,
                "The loot button labels the item and the action while the button owns touch input");
        }
    }
}
#endif
