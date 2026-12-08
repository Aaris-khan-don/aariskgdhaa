#if UNITY_EDITOR
using System;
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
        private static readonly int LandscapeWidth =
            MapHudRequested && Environment.GetEnvironmentVariable("AARIS_MAP_HUD_WIDE") == "1" ? 1600 : 1280;
        private static int mapHudStep;
        private static float savedMatchStart;
        private static RawImage mapAtlas;
        private static Button mapClose, bagClose;

        private static void MapHud()
        {
            var relief = (MaskableGraphic)Read(awareness, "minimap");
            if (mapHudStep == 0)
            {
                if (!(bool)Read(relief, "HasTerrain") || !(bool)Read(director, "zonePlanReady") || !inventory.HasGun)
                {
                    Require(Time.time - phaseStarted < 45f, "MAP_HUD_NOT_READY_AFTER_TOUCHDOWN");
                    return;
                }
                Rect world = (Rect)Read(relief, "WorldBounds");
                Check(world == Rect.MinMaxRect(-1000f, -1000f, 1000f, 1000f),
                    "Map bounds match the four 1 km native terrain tiles");
                VerifyMinimapCoordinates();
                CheckMapControls();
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
                var values = (Text[])Read(awareness, "bagValues");
                Check(MapBlocksInput() && !inventory.Aiming && values[0].text == inventory.Current.DisplayName &&
                    values[1].text == inventory.Current.Magazine + " / " + inventory.Current.Reserve,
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
            health.RestoreHealth(health.MaximumHealth);
            AarisTacticalAwareness.ResetForNewMatch();
            Check(!MapBlocksInput() && !(bool)Read(awareness, "hasWaypoint") &&
                AarisTacticalAwareness.LiveSoundCount == 0, "Match reset clears panels, pins and sound contacts");
            phaseStarted = Time.time;
            phase = 4;
        }

        private static bool MapBlocksInput() =>
            (bool)Call(typeof(AarisTacticalAwareness), "BlocksPlayerInput", motor.transform);

        private static void CheckMapControls()
        {
            var hud = Object.FindFirstObjectByType<AarisBattleHUD>();
            var weaponHud = Object.FindFirstObjectByType<AarisWeaponHUD>();
            var actions = hud.GetComponentsInChildren<AarisHudButton>(true);
            string[] captions = { "FIRE", "JUMP", "CROUCH", "LIE DOWN", "SPRINT" };
            Check(actions.Length == captions.Length, "Five action controls retain the original input bindings");
            foreach (var action in actions)
            {
                int index = Convert.ToInt32(Read(action, "Kind"));
                var label = action.GetComponentInChildren<Text>();
                Check(label != null && label.text == captions[index] && !label.raycastTarget,
                    "Touch label is readable without blocking its action", captions[index]);
            }
            var labels = weaponHud.GetComponentsInChildren<Text>(true);
            Check(Array.Exists(labels, label => label.text == "PICK UP" && !label.raycastTarget),
                "Pickup control explicitly identifies what the tap does");
        }
    }
}
#endif
