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
        private static readonly int LandscapeWidth =
            MapHudRequested && Environment.GetEnvironmentVariable("AARIS_MAP_HUD_WIDE") == "1" ? 1600 : 1280;
        private static int mapHudStep;
        private static int firstMapReliefId;
        private static float savedMatchStart;
        private static RawImage mapAtlas;
        private static Button mapClose, bagClose;
        private static AarisVehicleSession hudDriver;
        private static AarisVehicleMotor hudCar;
        private static bool capturedRestartHud;

        private static void MapHud()
        {
            if (mapHudStep == 0 && MobileHudRequested && !RunMobileHudActions()) return;
            var relief = (MaskableGraphic)Read(awareness, "minimap");
            if (mapHudStep == 0)
            {
                bool mapReady = (bool)Read(relief, "HasTerrain"), zoneReady = (bool)Read(director, "zonePlanReady");
                if (!mapReady || !zoneReady)
                {
                    if (Time.time - phaseStarted >= 55f)
                        Require(false, "MAP_HUD_NOT_READY_AFTER_TOUCHDOWN terrain=" + mapReady + " zone=" + zoneReady);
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
                savedMatchStart = (float)Read(director, "startedAt");
                Set(director, "startedAt", Time.time - 195f);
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
                var zones = Read(awareness, "overviewZones");
                var blue = (Vector3)Read(zones, "current");
                var white = (Vector3)Read(zones, "forecast");
                float metresToUnits = mapAtlas.rectTransform.rect.width / 2000f;
                Check(Mathf.Abs(blue.z - director.SafeZoneRadius * metresToUnits) < .5f &&
                    Mathf.Abs(white.z - 360f * metresToUnits) < .01f && blue.z > white.z,
                    "Shrinking blue and forecast white rings agree with live director radii");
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
                RequestScreenshot("map-hud-full-zone");
                mapHudStep = 5;
                return;
            }
            if (mapHudStep == 5)
            {
                Set(director, "startedAt", savedMatchStart);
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
            Finish(true, "");
        }

        private static bool MapBlocksInput() =>
            (bool)Call(typeof(AarisTacticalAwareness), "BlocksPlayerInput", motor.transform);

        private static bool IsMapHudCapture(string path) =>
            Path.GetFileName(path).StartsWith("map-hud-", StringComparison.Ordinal) ||
            Path.GetFileName(path).StartsWith("mobile-hud-", StringComparison.Ordinal);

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
                floor.GetComponentsInChildren<Image>(true).Length == 3 &&
                floor.GetComponentInChildren<Text>(true) == null, "A pictogram and preview identify reachable loot");
        }
    }
}
#endif
