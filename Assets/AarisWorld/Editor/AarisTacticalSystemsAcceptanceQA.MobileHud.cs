#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private static readonly bool MobileHudRequested =
            Environment.GetEnvironmentVariable("AARIS_MOBILE_HUD_QA") == "1";
        private static readonly bool CompactHudRequested =
            Environment.GetEnvironmentVariable("AARIS_COMPACT_HUD_QA") == "1";
        private static int compactHudStep;
        private static int mobileStep, mobileVehicleStep;
        private static float mobileDeadline, mobileDroppedAt, earliestLayoutCheck;
        private static AarisEquippedGun firstHudGun;
        private static AarisWeaponLootWorld mobileLoot;
        private static Button mobilePickup;
        private static int mobileDropSlot;
        private static GameObject mobileLootFloor;
        private static GameObject mobileVehicleTrack;
        private static AarisVehicleWorld mobileVehicleWorld;
        private static object mobileCarRecord;
        private static int mobileCarTypeIndex;
        private static Vector3 mobileCarOrigin;
        private static AarisVehicleHUD mobileVehicleHud;

        private static void VerifyCompactSoundTurnover()
        {
            var icons = (Image[])Read(awareness, "radarSounds");
            var queue = Read(awareness, "sounds");
            var draw = (Action<float, float>)Delegate.CreateDelegate(typeof(Action<float, float>),
                awareness, awareness.GetType().GetMethod("DrawSounds", Members));
            Vector3 here = motor.transform.position;
            float now = Time.time;
            Call(queue, "ResetForNewMatch");
            Require(AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep,
                here + Vector3.right * 20f, -71001) &&
                AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Vehicle,
                here + Vector3.forward * 30f, -71002), "COMPACT_SOUND_SETUP");
            long events = 0;
            int missing = 0;
            using (var meter = new AarisCombatSoakAllocationScope())
            {
                // Alternate six far and six near reports from the same sources.
                // Warm both paths first. Measure just the synchronous redraw.
                for (int pass = 0; pass < 34; pass++)
                {
                    float range = pass % 2 == 0 ? 165f : 2f;
                    for (int i = 0; i < 6; i++)
                        Require(AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire,
                            here + Vector3.right * (range + i), -71100 - i), "COMPACT_SHOT_SETUP");
                    if (pass >= 2) meter.Start();
                    draw(0f, now);
                    if (pass >= 2) events += meter.Stop().events;
                    int shown = 0;
                    foreach (var icon in icons) if (icon.gameObject.activeSelf) shown++;
                    if (shown != 2) missing++;
                }
            }
            Debug.Log("COMPACT_SOUND_TURNOVER missing=" + missing + " events=" + events);
            Check(missing == 0, "Steps and engines keep their radar slots during gunfire");
            Check(events == 0, "Warmed compact cue redraws avoid managed allocations");
            Call(awareness, "DrawOverview", here, 0f);
            var markers = (Image[])Read(awareness, "overviewSounds");
            var shot = (Sprite)Call(awareness, "SoundSprite", AarisTacticalSoundKind.Gunfire);
            Check(shot != null && Array.TrueForAll(markers, mark => mark.gameObject.activeSelf && mark.sprite == shot),
                "The full map still shows all six higher-priority shots");
            Call(queue, "ResetForNewMatch");
            draw(0f, now);
        }

        private static void VerifySoundTurnBeforePoll()
        {
            var queue = Read(awareness, "sounds");
            var icon = ((Image[])Read(awareness, "radarSounds"))[0];
            Transform camera = motor.AimCamera.transform;
            Quaternion saved = camera.rotation;
            Vector3 here = motor.transform.position;
            var wake = typeof(AarisTacticalAwareness).GetMethod("WakeBountyDisplay", Members);
            try
            {
                Call(queue, "ResetForNewMatch");
                Require(AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep,
                    here + Vector3.forward * 24f, -72001), "TURN_FOOTSTEP_SETUP");
                camera.rotation = Quaternion.identity;
                Set(awareness, "nextSoundAt", 0f);
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                float radius = icon.rectTransform.anchoredPosition.y;
                Require(icon.gameObject.activeSelf && radius > 5f, "TURN_FOOTSTEP_VISIBLE");

                // The full map can drain expired entries before the radar poll.
                Call(queue, "ResetForNewMatch");
                Set(awareness, "nextSoundAt", 0f);
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                Check(!icon.gameObject.activeSelf && AarisTacticalAwareness.VisibleSoundCount == 0,
                    "An empty queue retires the last sampled radar icon");

                Set(awareness, "nextSoundAt", 0f);
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                Require(AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep,
                    here + Vector3.forward * 24f, -72001), "QUIET_TURN_SETUP");
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                Check(!icon.gameObject.activeSelf && (float)Read(awareness, "nextSoundAt") > Time.unscaledTime,
                    "A quiet poll preserves the sound deadline during an early HUD refresh");
                Set(awareness, "nextSoundAt", 0f);
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                Check(icon.gameObject.activeSelf && AarisTacticalAwareness.VisibleSoundCount == 1,
                    "The next poll shows the first footstep after silence");
                // A newer report must wait for the regular sound poll.
                Require(AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep,
                    here + Vector3.right * 24f, -72001), "TURN_REFRESH_SETUP");
                foreach (float yaw in new[] { 90f, -90f, 180f })
                {
                    camera.rotation = Quaternion.Euler(0f, yaw, 0f);
                    wake.Invoke(null, null);
                    Call(awareness, "LateUpdate");
                    Vector2 expected = Quaternion.Euler(0f, 0f, yaw) * (Vector3.up * radius);
                    Check(icon.gameObject.activeSelf && Vector2.Distance(
                        icon.rectTransform.anchoredPosition, expected) < .05f,
                        "Early HUD refresh rotates the last sampled footstep at " + yaw + " degrees");
                }
                camera.rotation = Quaternion.identity;
                Set(awareness, "nextSoundAt", 0f);
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                Check(Vector2.Distance(icon.rectTransform.anchoredPosition, Vector2.right * radius) < .05f,
                    "The next sound poll picks up the newer position");
                var sampled = (AarisTacticalSoundEvent[])Read(awareness, "visibleSounds");
                sampled[0].Position = here + Vector3.right * (sampled[0].Range + 1f);
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                Check(!icon.gameObject.activeSelf, "An early refresh hides out-of-range sounds");
                sampled[0].Position = here + Vector3.right * 24f;
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                Require(icon.gameObject.activeSelf, "TURN_REENTERED_RANGE");
                sampled[0].ExpiresAt = Time.time;
                wake.Invoke(null, null);
                Call(awareness, "LateUpdate");
                Check(!icon.gameObject.activeSelf, "An early refresh hides expired sounds");
            }
            finally
            {
                camera.rotation = saved;
                Call(queue, "ResetForNewMatch");
                Set(awareness, "nextSoundAt", 0f);
                wake.Invoke(null, null);
            }
        }

        private static void VerifyCompactMatchHud()
        {
            if (compactHudStep >= 2)
            {
                if (HeadlessSimulation) { Finish(true, ""); return; }
                VerifyCompactHitCapture();
                return;
            }
            if (Time.time - phaseStarted < .55f || !AarisTacticalAwareness.IsVisible) return;
            var mini = (RectTransform)Read(awareness, "radarRoot");
            var relief = Read(awareness, "minimap");
            bool terrainReady = (bool)Read(relief, "HasTerrain");
            if (Time.time - phaseStarted >= (compactHudStep == 0 ? 55f : 4f))
                throw new InvalidOperationException("COMPACT_HUD_FIXTURE_TIMEOUT step=" + compactHudStep +
                    " terrain=" + terrainReady + " director=" + Read(director, "started") +
                    " prewarmed=" + Read(director, "rivalVisualPrewarmComplete") +
                    " spawned=" + Read(director, "spawnedRivals"));
            if (!terrainReady) return;

            if (compactHudStep == 0)
            {
                var roster = (Array)Read(director, "rivals");
                int rivalSlot = 0;
                for (; rivalSlot < roster.Length; rivalSlot++)
                    if (roster.GetValue(rivalSlot) is Component actor &&
                        actor != null && actor.gameObject.activeInHierarchy &&
                        actor.GetComponent<AarisOfflineHealth>() is AarisOfflineHealth rivalHealth &&
                        !rivalHealth.IsDead) break;
                if (rivalSlot == roster.Length) return;
                var style = typeof(AarisWeaponHUD).Assembly.GetType("Aaris.MapReview.AarisMobileHudStyle", true);
                style.GetField("SafeAreaOverride", Members).SetValue(null,
                    new Rect(66f, 12f, Screen.width - 97f, Screen.height - 36f));
                Vector3 source = motor.transform.position + Vector3.right * 20f;
                Require(AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire, source, rivalSlot + 1),
                    "COMPACT_HUD_FIXTURE_GUNSHOT_REJECTED");
                health.ApplyExplosionDamage(40f, motor.gameObject, source);
                AarisTacticalAwareness.NotifyHit(motor.gameObject, true);
                phaseStarted = Time.time;
                compactHudStep++;
                return;
            }

            var arrows = (Image[])Read(awareness, "attackerBearings");
            if (!Array.Exists(arrows, arrow => arrow.gameObject.activeInHierarchy)) return;
            Check(mini.anchorMin == Vector2.up && mini.gameObject.activeInHierarchy,
                "The minimap stays in the upper left safe corner");
            Check((bool)Read(relief, "usesBakedRelief"),
                "The island map shows its authored relief without sampling terrain during the match");
            Check(Array.TrueForAll(arrows, arrow => arrow.transform.IsChildOf(mini)),
                "Recent hostile fire indicates its direction inside the minimap");
            foreach (string name in new[] { "compassRoot", "enemyLayer", "huntGuide", "eliminationBadge" })
                Check(!((RectTransform)Read(awareness, name)).gameObject.activeInHierarchy,
                    "Compact play leaves the centre and the top of the screen clear", name);
            Check(Array.TrueForAll((RectTransform[])Read(awareness, "feedRows"), row => !row.gameObject.activeInHierarchy) &&
                Array.Exists((Component[])Read(awareness, "damageArcs"), arc => arc.gameObject.activeInHierarchy &&
                    !((MaskableGraphic)arc).raycastTarget) &&
                !((Component)Read(awareness, "environmentDamage")).gameObject.activeInHierarchy,
                "A directional hit shows a passive arc and keeps the feed and environmental ring hidden");
            var healthRing = (Image)Read(tactical, "healthRing");
            Check(healthRing.gameObject.activeInHierarchy && healthRing.fillAmount < 1f &&
                healthRing.transform.IsChildOf((RectTransform)Read(tactical, "medkitButton")) && !healthRing.raycastTarget,
                "Recent damage updates health inside the non-blocking medkit control");
            Check(Read(director, "statusCanvas") == null, "Compact play has no standalone match banner");
            VerifyTouchLayout("compact match", false);
            var map = ((RectTransform)Read(awareness, "mapButton")).GetComponent<Button>();
            var mapPage = (RectTransform)Read(awareness, "mapPage");
            Tap(map);
            Check(MapBlocksInput() && mapPage.gameObject.activeInHierarchy,
                "The minimap still opens the full map");
            if (HeadlessSimulation) VerifyCompactSoundTurnover();
            Tap(mapPage.Find("CLOSE").GetComponent<Button>());
            Check(!MapBlocksInput(), "Closing the map restores controls");
            if (HeadlessSimulation) VerifySoundTurnBeforePoll();
            RequestScreenshot("compact-match-hud");
            compactHudStep++;
        }

        // The settled layout capture deliberately waits for shaders and map
        // controls. Photograph a separate transient hit before its .8 s fade.
        private static void VerifyCompactHitCapture()
        {
            const string name = "compact-incoming-right";
            if (compactHudStep == 2)
            {
                health.RestoreHealth(health.MaximumHealth);
                Call(health, "RemoveArmor", false);
                var shooter = new GameObject("QA right-hand bullet source");
                try
                {
                    Vector3 right = Vector3.Cross(Vector3.up, motor.AimCamera.transform.forward).normalized;
                    shooter.transform.position = motor.transform.position + 20f * right;
                    health.ApplyHitDamage(health.CurrentHealth - 40f, shooter, false);
                }
                finally { Object.Destroy(shooter); }
                compactHudStep++;
                return;
            }
            if (compactHudStep == 3)
            {
                var feedback = motor.GetComponent<AarisCombatFeedbackHUD>();
                Check((bool)Read(feedback, "lowHealth") &&
                    ((Text)Read(feedback, "healthText")).text == "HP 40 / 200" &&
                    AarisTacticalAwareness.ActiveDamageArcs > 0,
                    "Right-hand bullet triggers the health warning and a live bearing");
                RequestScreenshot(name);
                compactHudStep++;
                return;
            }
            var image = new Texture2D(2, 2, TextureFormat.RGB24, false);
            try
            {
                Require(ImageConversion.LoadImage(image, File.ReadAllBytes(Path.Combine(folder, name + ".png")), false) &&
                    image.width == LandscapeWidth && image.height == 720, "COMPACT_HIT_CAPTURE_SIZE");
                Color32[] pixels = image.GetPixels32();
                int red = 0;
                int radius = Mathf.RoundToInt(97f * Mathf.Sqrt(image.width / 960f * (image.height / 540f)));
                for (int y = -radius / 3; y <= radius / 3; y++)
                    for (int x = radius - 21; x <= radius + 10; x++)
                    {
                        Color32 pixel = pixels[(image.height / 2 + y) * image.width + image.width / 2 + x];
                        if (pixel.r > 110 && pixel.r > pixel.g + 65 && pixel.r > pixel.b + 65) red++;
                    }
                Check(red >= 48, "Red arc renders on the shooter side of the crosshair", "red pixels=" + red);
            }
            finally { Object.DestroyImmediate(image); }
            Finish(true, "");
        }

        private static bool RunMobileHudActions()
        {
            var weaponHud = Object.FindFirstObjectByType<AarisWeaponHUD>();
            switch (mobileStep)
            {
                case 0:
                    if (!inventory.HasGun || !(bool)Read(Read(awareness, "minimap"), "HasTerrain")) return false;
                    VerifyPreciseDrags();
                    // Insets simulate a left cutout and small top and right
                    // system insets in both requested GameView aspect ratios.
                    var style = typeof(AarisWeaponHUD).Assembly.GetType("Aaris.MapReview.AarisMobileHudStyle", true);
                    if (!HeadlessSimulation)
                        style.GetField("SafeAreaOverride", Members).SetValue(null,
                            new Rect(66f, 12f, Screen.width - 97f, Screen.height - 36f));
                    mobileLoot = Object.FindFirstObjectByType<AarisWeaponLootWorld>();
                    mobilePickup = (Button)Read(weaponHud, "pickupButton");
                    firstHudGun = inventory.Current;
                    AarisEquippedGun spare = (AarisEquippedGun)Read(inventory, "Stowed");
                    if (spare != null)
                        Require((bool)Call(inventory, "TryRemoveGun", spare, null), "QA_SPARE_SLOT_SETUP");
                    // Hold the actual floor transactions on a clear, native
                    // support so random rivals and streamed scenery cannot
                    // stand between this fixture and its deliberately placed loot.
                    mobileLootFloor = new GameObject("QA Mobile HUD loot floor", typeof(BoxCollider));
                    mobileLootFloor.transform.position = motor.transform.position + Vector3.up * 45f;
                    mobileLootFloor.GetComponent<BoxCollider>().size = new Vector3(22f, .5f, 22f);
                    PlacePlayer(mobileLootFloor.transform.position + Vector3.up * .34f);
                    PlaceHudLoot("Sniper");
                    mobileDeadline = Time.unscaledTime + 8f;
                    earliestLayoutCheck = Time.unscaledTime + .55f;
                    mobileStep++;
                    return false;

                case 1:
                    Require(Time.unscaledTime < mobileDeadline, "SPARE_SLOT_DID_NOT_AUTO_PICKUP");
                    if (!inventory.HasStowedGun || Time.unscaledTime < earliestLayoutCheck) return false;
                    Check(inventory.Current == firstHudGun, "A spare slot fills without pulling the gun out of the player's hands");
                    int firstSlot = (int)Read(inventory, "SelectedSlot");
                    var slots = (Array)Read(weaponHud, "slots");
                    var spareGun = (AarisEquippedGun)Read(inventory, "Stowed");
                    Tap((Button)Read(slots.GetValue(1 - firstSlot), "button"));
                    Check(inventory.Current == spareGun && (int)Read(inventory, "SelectedSlot") == 1 - firstSlot,
                        "Direct tap draws the exact alternate slot");
                    Tap((Button)Read(slots.GetValue(firstSlot), "button"));
                    Check(inventory.Current == firstHudGun, "A second direct tap restores the original slot");
                    VerifyTwoFirePointers();
                    VerifyTouchLayout("foot", false);
                    Check(!mobilePickup.gameObject.activeInHierarchy, "The floor prompt stays hidden after filling the spare slot");
                    RequestScreenshot("mobile-hud-foot");
                    mobileStep++;
                    return false;

                case 2:
                    VerifyShortFireSwipe();
                    PlaceHudLoot("Pistol");
                    mobileDeadline = Time.unscaledTime + 8f;
                    mobileStep++;
                    return false;

                case 3:
                    Require(Time.unscaledTime < mobileDeadline, "SWAP_PICTOGRAM_NOT_SHOWN");
                    if (!mobilePickup.gameObject.activeInHierarchy) return false;
                    VerifyFireHandoff();
                    VerifyCanceledJumpAndGrenadeRelease();
                    VerifyReadyTapBeforeTactical();
                    Check(inventory.Current == firstHudGun && inventory.HasStowedGun, "Full slots require a deliberate tap to swap");
                    var suggested = (AarisWeaponPickup)Read(mobileLoot, "manualPickup");
                    Check(suggested != null && ((Text)Read(weaponHud, "pickupName")).text == suggested.Spec.displayName &&
                        ((Text)Read(weaponHud, "pickupAction")).text == "SWAP",
                        "The floor button names the weapon the swap will install");
                    VerifyTouchLayout("loot", false);
                    RequestScreenshot("mobile-hud-loot");
                    mobileStep++;
                    return false;

                case 4:
                    Call(firstHudGun, "EjectCasingNow");
                    var pictured = (AarisWeaponPickup)Read(mobileLoot, "manualPickup");
                    Require(pictured != null && pictured.Spec.category == "Pistol", "PISTOL_CARD_FIXTURE_REQUIRED");
                    var expected = pictured.State;
                    var selected = (int)Read(inventory, "SelectedSlot");
                    var otherOffer = PlaceHudLoot("SMG");
                    var otherPickup = (AarisWeaponPickup)Read(otherOffer, "visible");
                    try
                    {
                        // The normal loot tick can select another candidate
                        // after the card is drawn and before this tap arrives.
                        Set(mobileLoot, "manualPickup", otherPickup);
                        Tap(mobilePickup);
                        Check(pictured.IsConsumed && !otherPickup.IsConsumed,
                            "A change in the nearby scan cannot swap the weapon pictured on the loot card");
                        // A matching pistol reuses the held component. Verify the
                        // actual transfer before another frame can fire or reload.
                        var held = inventory.Current != null ? inventory.Current.CaptureState() : null;
                        Check(expected != null && held != null && ReferenceEquals(held.Spec, expected.Spec) &&
                            held.SpreadSeed == expected.SpreadSeed && held.Magazine == expected.Magazine &&
                            held.Reserve == expected.Reserve && held.Reloading == expected.Reloading &&
                            held.ReloadUntil == expected.ReloadUntil && held.NextShotAt == expected.NextShotAt &&
                            (int)Read(inventory, "SelectedSlot") == selected,
                            "Floor swap transfers the pictured weapon state into the selected slot");
                    }
                    finally { Call(mobileLoot, "UndoDrop", otherOffer); }
                    mobileStep++;
                    return false;

                case 5:
                    Check(inventory.Current != null && inventory.Current.Spec.category == "Pistol" && inventory.HasStowedGun,
                        "Manual floor tap installs the incoming weapon in the selected slot");
                    health.TryEquipHelmet();
                    health.TryEquipSupplyVest();
                    tactical.TryGiveGrenades(2);
                    Tap(((RectTransform)Read(awareness, "bagButton")).GetComponent<Button>());
                    Check(MapBlocksInput() && !battle.FireHeld, "Inventory gives touch authority to its overlay");
                    mobileDropSlot = (int)Read(inventory, "SelectedSlot");
                    RequestScreenshot("mobile-hud-drop");
                    mobileStep++;
                    return false;

                case 6:
                    var bag = (Array)Read(awareness, "bagWeapons");
                    var other = bag.GetValue(1 - mobileDropSlot);
                    var drops = (Button[])Read(awareness, "bagDrops");
                    int grenades = (int)Read(tactical, "GrenadeCount");
                    Tap(drops[5]);
                    Check((int)Read(tactical, "GrenadeCount") == grenades - 1, "Drop transfers exactly one grenade from the bag to the floor");
                    Tap((Button)Read(other, "drop"));
                    Check(!inventory.HasStowedGun && inventory.Current.Spec.category == "Pistol",
                        "Dropping the spare slot leaves the selected firearm in hand");
                    Tap(((RectTransform)Read(awareness, "bagPage")).Find("CLOSE").GetComponent<Button>());
                    mobileDroppedAt = Time.unscaledTime;
                    mobileStep++;
                    return false;

                case 7:
                    if (Time.unscaledTime - mobileDroppedAt < .6f) return false;
                    Check(!inventory.HasStowedGun, "A voluntary drop remains on the floor while inside pickup radius");
                    Check(mobilePickup.gameObject.activeInHierarchy, "An owner drop offers an immediate deliberate pickup");
                    Tap(mobilePickup);
                    mobileDeadline = Time.unscaledTime + 8f;
                    mobileStep++;
                    return false;

                case 8:
                    Require(Time.unscaledTime < mobileDeadline, "MANUAL_OWNER_PICKUP_DID_NOT_COMMIT");
                    if (!inventory.HasStowedGun && !mobilePickup.gameObject.activeInHierarchy) return false;
                    // Nearby dropped supplies can win the first context tap.
                    // Try the next reachable floor pickup once its icon reappears.
                    if (!inventory.HasStowedGun)
                    {
                        Tap(mobilePickup);
                        return false;
                    }
                    Check(inventory.HasGun, "A deliberate pickup can recover the weapon without waiting for auto-pickup");
                    VerifyOwnerLock();
                    PlacePlayer(naturalGroundPosition + Vector3.up * .1f);
                    Object.Destroy(mobileLootFloor);
                    mobileLootFloor = null;
                    mobileStep++;
                    return true;

                default: return true;
            }
        }

        private static object PlaceHudLoot(string id)
        {
            var spec = AarisWeaponCatalog.Get(id);
            Require(spec != null, "HUD_QA_WEAPON_NOT_IN_CATALOG_" + id);
            var floor = new object[] { Vector3.zero, Quaternion.identity, true };
            Require((bool)Call(mobileLoot, "TryFindDropSpot", floor), "HUD_QA_REACHABLE_FLOOR_REQUIRED");
            var state = new AarisWeaponState(spec, 0x41524953u);
            object record = Call(mobileLoot, "CreateDropped", state, floor[0], floor[1], false, false);
            Require(record != null, "HUD_QA_COULD_NOT_SPAWN_NATIVE_LOOT");
            if (PresentationOnly && id == "Pistol")
                AarisNativePresentationIsolation.IncludeVisualHierarchy(((Component)Read(record, "visible")).gameObject);
            return record;
        }

        private static void VerifyOwnerLock()
        {
            Type type = typeof(AarisWeaponLootWorld).Assembly.GetType("Aaris.MapReview.AarisOwnerDropLock", true);
            object state = Activator.CreateInstance(type, Members, null, new object[] { 10f }, null);
            Check(!(bool)Call(state, "AllowsAutoPickup", 1f, 13.6f) &&
                !(bool)Call(state, "AllowsAutoPickup", 20f, 11f) &&
                !(bool)Call(state, "AllowsAutoPickup", 1f, 13.4f) &&
                (bool)Call(state, "AllowsAutoPickup", 1f, 13.6f),
                "Auto-pickup requires both leaving the radius and the 3.5 second cooldown");
        }

        private static void Tap(Button button)
        {
            Require(button != null && button.isActiveAndEnabled && button.interactable,
                "VISIBLE_TAP_TARGET_REQUIRED_" + (button == null ? "missing" : button.name));
            var finger = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            ExecuteEvents.Execute(button.gameObject, finger, ExecuteEvents.pointerClickHandler);
        }

        private static void VerifyPreciseDrags()
        {
            // Deliver two events before the motor tick. A repeated packet at
            // the press point must not spend this frame's one camera turn.
            var hud = Object.FindFirstObjectByType<AarisBattleHUD>();
            var fire = hud.transform.Find("Mobile Battle Canvas/Safe Area/HUD Fire").GetComponent<AarisHudButton>();
            var finger = new PointerEventData(EventSystem.current) { pointerId = 36, position = new Vector2(240f, 150f) };
            float yaw = (float)Read(motor, "yaw");
            fire.OnPointerDown(finger);
            finger.delta = new Vector2(-14f, 0f);
            fire.OnDrag(finger);
            bool still = (float)Read(motor, "yaw") == yaw;
            Vector2 travel = new Vector2(7f, 0f);
            finger.position += travel;
            finger.delta = Vector2.zero;
            fire.OnDrag(finger);
            Vector2 second = new Vector2(3f, -4f);
            finger.position += second;
            fire.OnDrag(finger);
            Vector2 tail = new Vector2(6f, 1f);
            finger.position += tail;
            finger.delta = tail;
            fire.OnPointerUp(finger);
            float expected = AarisThirdPersonPlayer.SwipeDegrees(travel + second + tail, Screen.height).x *
                ((float)Read(motor, "lookSensitivity") / .12f *
                    (float)Call(motor, "SwipeLookScale", Mathf.Clamp(Time.deltaTime, 0f, .15f)));
            float actual = Mathf.DeltaAngle(yaw, (float)Read(motor, "yaw"));
            Check(still && !battle.FireHeld && Mathf.Abs(actual - expected) < .001f,
                "Fire applies only new owner travel after a repeated drag", $"expected={expected} actual={actual}");

            bool Continues(TouchPhase phase, int down) =>
                (bool)Call(typeof(AarisHudButton), "ContinuesPress", phase, down, 18);
            Check(Continues(TouchPhase.Began, 18) && !Continues(TouchPhase.Began, 17) &&
                Continues(TouchPhase.Moved, 17) && Continues(TouchPhase.Stationary, 17) &&
                !Continues(TouchPhase.Ended, 18) && !Continues(TouchPhase.Canceled, 18),
                "A reused finger ID cannot inherit another button's hold");

            bool CancelRelease(bool found, TouchPhase phase, bool mobile, int count) =>
                (bool)Call(typeof(AarisHudButton), "CancelNativeRelease", found, phase, mobile, count);
            Check(!CancelRelease(true, TouchPhase.Ended, true, 1) &&
                CancelRelease(true, TouchPhase.Canceled, true, 1) &&
                CancelRelease(true, TouchPhase.Began, true, 1) &&
                CancelRelease(false, TouchPhase.Began, true, 0) &&
                CancelRelease(false, TouchPhase.Began, false, 1) &&
                !CancelRelease(false, TouchPhase.Began, false, 0),
                "Native lost, cancelled or recycled release cannot act as a quick tap");

            var area = new GameObject("QA Drop Stick", typeof(RectTransform));
            try
            {
                var stick = area.AddComponent<AarisOfflineDropStick>();
                stick.Build();
                var steering = new PointerEventData(EventSystem.current) { pointerId = 37 };
                var other = new PointerEventData(EventSystem.current) { pointerId = 38 };
                stick.OnPointerDown(steering);
                ExecuteEvents.Execute(area, steering, ExecuteEvents.initializePotentialDrag);
                stick.OnPointerDown(other);
                ExecuteEvents.Execute(area, other, ExecuteEvents.initializePotentialDrag);
                Check(!steering.useDragThreshold && other.useDragThreshold,
                    "Only the steering thumb bypasses the extra UI drag threshold");
                steering.position += new Vector2(6f, 0f);
                stick.OnDrag(steering);
                Vector2 initial = stick.Value;
                other.position += new Vector2(-90f, 25f);
                stick.OnDrag(other);
                stick.OnPointerUp(other);
                Check(initial.x > 0f && initial.x < .25f && initial.y == 0f && stick.Value == initial,
                    "A small parachute correction survives an unrelated drag and lift");
                stick.OnCancel(steering);
                Check(stick.Value == Vector2.zero, "Cancel centres the parachute stick");
            }
            finally { Object.Destroy(area); }
        }

        private static void VerifyTwoFirePointers()
        {
            var hud = Object.FindFirstObjectByType<AarisBattleHUD>();
            var left = hud.transform.Find("Mobile Battle Canvas/Safe Area/HUD Left Fire").GetComponent<AarisHudButton>();
            var right = hud.transform.Find("Mobile Battle Canvas/Safe Area/HUD Fire").GetComponent<AarisHudButton>();
            var a = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left, pointerId = 31 };
            var b = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left, pointerId = 32, delta = new Vector2(15f, 0f) };
            left.OnPointerDown(a);
            right.OnPointerDown(b);
            left.OnInitializePotentialDrag(a);
            right.OnInitializePotentialDrag(b);
            Check(!a.useDragThreshold && !b.useDragThreshold, "Both fire buttons accept micro-aim");
            float startYaw = (float)Read(motor, "yaw");
            b.position += b.delta;
            right.OnDrag(b);
            float dragged = (float)Read(motor, "yaw");
            Check(dragged > startYaw && battle.FireHeld, "Right fire drag turns while shooting");
            a.delta = new Vector2(-25f, 0f);
            a.position += a.delta;
            left.OnDrag(a);
            Check((float)Read(motor, "yaw") == dragged, "Two fire drags do not stack in one frame");
            var leftIcon = (Image)Read(left, "symbol");
            Call(left, "SetSelected", true);
            Check(leftIcon.rectTransform.localScale.x < 1f, "Local fire press shrinks the icon");
            left.OnPointerUp(a);
            Call(left, "SetSelected", true);
            Check(leftIcon.rectTransform.localScale == Vector3.one,
                "Left icon recovers while right fire keeps the action selected");
            Check(battle.FireHeld, "Releasing left fire preserves the separate right-hand held pointer");
            right.OnPointerUp(b);
            Check(!battle.FireHeld, "Releasing the last fire finger clears firing");
        }

        private static void VerifyFireHandoff()
        {
            var hud = Object.FindFirstObjectByType<AarisBattleHUD>();
            var fire = hud.transform.Find("Mobile Battle Canvas/Safe Area/HUD Fire").GetComponent<AarisHudButton>();
            var first = new PointerEventData(EventSystem.current) { pointerId = 34 };
            var next = new PointerEventData(EventSystem.current) { pointerId = 35, position = new Vector2(20f, 0f) };
            float start = (float)Read(motor, "yaw");
            fire.OnPointerDown(first);
            fire.OnPointerDown(next);
            first.delta = new Vector2(8f, 0f);
            first.position += first.delta;
            fire.OnDrag(first);
            float afterFirst = (float)Read(motor, "yaw");
            next.delta = new Vector2(12f, 0f);
            next.position += next.delta;
            fire.OnDrag(next);
            fire.OnPointerUp(first);
            Check(battle.FireHeld && afterFirst > start && (float)Read(motor, "yaw") == afterFirst,
                "Waiting finger holds Fire without steering before takeover");
            next.delta = new Vector2(5f, 0f);
            next.position += next.delta;
            fire.OnPointerUp(next);
            float expected = AarisThirdPersonPlayer.SwipeDegrees(first.delta + next.delta, Screen.height).x *
                ((float)Read(motor, "lookSensitivity") / .12f *
                    (float)Call(motor, "SwipeLookScale", Mathf.Clamp(Time.deltaTime, 0f, .15f)));
            Check(!battle.FireHeld && Mathf.Abs(Mathf.DeltaAngle(start, (float)Read(motor, "yaw")) - expected) < .001f,
                "Same-frame handoff keeps both owner's real travel, not waiting movement",
                $"expected={expected} actual={Mathf.DeltaAngle(start, (float)Read(motor, "yaw"))}");
        }

        private static void VerifyCanceledJumpAndGrenadeRelease()
        {
            var hud = Object.FindFirstObjectByType<AarisBattleHUD>();
            var jump = hud.transform.Find("Mobile Battle Canvas/Safe Area/HUD Jump").GetComponent<AarisHudButton>();
            var touch = new PointerEventData(EventSystem.current) { pointerId = 80 };
            jump.OnPointerDown(touch);
            Check((bool)Read(motor, "HasBufferedJump"), "Jump press creates a short launch buffer");
            jump.OnCancel(new BaseEventData(EventSystem.current));
            Check(!(bool)Read(motor, "HasBufferedJump"), "Canceled jump revokes unconsumed buffer before movement");
            touch.pointerId = 81;
            jump.OnPointerDown(touch);
            jump.OnPointerUp(touch);
            Check((bool)Read(motor, "HasBufferedJump"), "Normal short jump tap retains buffer on release");

            int before = (int)Read(tactical, "GrenadeCount");
            Require(before > 0, "DEFERRED_GRENADE_FIXTURE_EMPTY");
            tactical.SetGrenadeAim(true);
            Require(tactical.GrenadeAiming, "DEFERRED_GRENADE_PRESS_REJECTED");
            Call(tactical, "CommitGrenadeAim");
            Check((bool)Read(tactical, "grenadeReleaseAfterCamera") &&
                (int)Read(tactical, "GrenadeCount") == before, "Jump plus grenade release waits for current frame camera");
            Call(tactical, "CancelTacticalInput");
            Call(tactical, "CompleteGrenadeRelease");
            Check(!tactical.GrenadeAiming && !(bool)Read(tactical, "grenadeReleaseAfterCamera") &&
                (int)Read(tactical, "GrenadeCount") == before, "Input cancellation revokes a pending grenade release");
            Call(motor, "CancelJumpInput");
        }

        private static void VerifyReadyTapBeforeTactical()
        {
            var hud = Object.FindFirstObjectByType<AarisBattleHUD>();
            var fire = hud.transform.Find("Mobile Battle Canvas/Safe Area/HUD Fire").GetComponent<AarisHudButton>();
            AarisEquippedGun gun = inventory.Current;
            var saved = gun.CaptureState();
            float savedDeadline = (float)Read(battle, "nextAttack");
            Require(saved.Spec != null && saved.Spec.magazineSize >= 3 && !saved.Reloading,
                "TACTICAL_TAP_FIXTURE_REQUIRES_SETTLED_GUN");
            int pointer = 90;
            void Ready(bool cooling, bool automatic = false)
            {
                var spec = AarisWeaponCatalog.Get(automatic ? "SMG" : "Pistol");
                Require(spec != null && spec.Valid && spec.automatic == automatic,
                    "READY_TAP_AUTHORED_WEAPON_SPEC");
                gun.Configure(new AarisWeaponState(spec, spec.magazineSize, spec.reserveAmmo,
                    0f, cooling ? Time.time + .08f : 0f, false, saved.SpreadSeed));
                battle.Equip(gun);
            }
            void TapFire()
            {
                var data = new PointerEventData(EventSystem.current)
                { pointerId = pointer++, button = PointerEventData.InputButton.Left };
                fire.OnPointerDown(data);
                fire.OnPointerUp(data);
            }
            try
            {
                for (int mode = 0; mode < 2; mode++)
                {
                    Ready(false, mode == 1);
                    int before = gun.Magazine;
                    int sequence = battle.AttackSequence;
                    TapFire();
                    if (mode == 0)
                    {
                        gloo.BeginAim();
                        Require(gloo.Aiming, "READY_TAP_WALL_AIM_REJECTED");
                        Call(gloo, "ReleaseFromTouch");
                        Check((bool)Read(gloo, "releaseAfterLook"), "WALL waits for a valid preceding same-frame shot");
                    }
                    else
                    {
                        tactical.SetGrenadeAim(true);
                        Require(tactical.GrenadeAiming, "READY_TAP_GRENADE_AIM_REJECTED");
                        Call(tactical, "CommitGrenadeAim");
                        Check((bool)Read(tactical, "grenadeReleaseAfterCamera"),
                            "FRAG waits for a valid preceding same-frame shot");
                    }
                    Check((bool)Read(battle, "HasCommittedTacticalTouch") && !battle.FireHeld &&
                        gun.Magazine == before && battle.AttackSequence == sequence,
                        "Completed ready tap is reserved for the final camera, not fired twice");
                    Call(motor, "PlaceCamera", false);
                    Call(battle, "FireAfterCamera");
                    Call(battle, "FireAfterCamera");
                    Check(gun.Magazine == before - 1 && battle.AttackSequence == sequence + 1 &&
                        !(bool)Read(battle, "HasCommittedTacticalTouch"),
                        "Fast tactical takeover preserves exactly one real shot with no replay");
                    Call(tactical, "CancelTacticalInput");
                }

                Ready(true);
                int coolingAmmo = gun.Magazine;
                TapFire();
                tactical.SetGrenadeAim(true);
                Check(!(bool)Read(battle, "HasCommittedTacticalTouch") &&
                    !(bool)Read(battle, "semiShotQueued"), "Cooling trigger is still cancelled by tactical takeover");
                Call(battle, "FireAfterCamera");
                Check(gun.Magazine == coolingAmmo, "Tactical takeover never bypasses the gun cooldown");
                Call(tactical, "CancelTacticalInput");

                Ready(false);
                int canceledAmmo = gun.Magazine;
                TapFire();
                tactical.SetGrenadeAim(true);
                Require((bool)Read(battle, "HasCommittedTacticalTouch"), "READY_TAP_CANCEL_FIXTURE");
                Call(tactical, "CancelTacticalInput");
                Call(battle, "FireAfterCamera");
                Check(gun.Magazine == canceledAmmo && !(bool)Read(battle, "HasCommittedTacticalTouch"),
                    "Focus or authority cancellation revokes even the ready same-frame reservation");
            }
            finally
            {
                Call(tactical, "CancelTacticalInput");
                battle.InterruptForTacticalAction();
                gun.Configure(saved);
                battle.Equip(gun);
                Set(battle, "nextAttack", savedDeadline);
            }
        }

        private static void VerifyShortFireSwipe()
        {
            var hud = Object.FindFirstObjectByType<AarisBattleHUD>();
            var left = hud.transform.Find("Mobile Battle Canvas/Safe Area/HUD Left Fire").GetComponent<AarisHudButton>();
            var touch = new PointerEventData(EventSystem.current) { pointerId = 33 };
            left.OnPointerDown(touch);
            float startYaw = (float)Read(motor, "yaw");
            touch.delta = new Vector2(-5f, 0f);
            touch.position += touch.delta;
            left.OnPointerUp(touch);
            Check((float)Read(motor, "yaw") < startYaw && !battle.FireHeld,
                "Short left fire swipe consumes release travel without a stuck trigger");
            Vector2 turn = AarisThirdPersonPlayer.SwipeDegrees(new Vector2(72f, 72f), 720);
            Vector2 dense = AarisThirdPersonPlayer.SwipeDegrees(new Vector2(108f, 108f), 1080);
            Check((turn - dense).sqrMagnitude < .000001f &&
                (turn - new Vector2(8.64f, 7.2f)).sqrMagnitude < .000001f,
                "Equal screen fractions deliver a consistent medium turn");
        }

        private static void VerifyTouchLayout(string stage, bool driving)
        {
            if (HeadlessSimulation) return;
            Canvas.ForceUpdateCanvases();
            var controls = new List<RectTransform>();
            foreach (var action in Object.FindObjectsByType<AarisHudButton>(FindObjectsSortMode.None))
                if (action.isActiveAndEnabled && !driving) controls.Add((RectTransform)action.transform);
            var weapons = Object.FindFirstObjectByType<AarisWeaponHUD>();
            if (!driving)
            {
                foreach (var rect in (List<RectTransform>)Read(weapons, "hitRects"))
                    if (rect.gameObject.activeInHierarchy) controls.Add(rect);
                foreach (var name in new[] { "medicalBacking", "wallBacking", "grenadeBacking" })
                    controls.Add(((Image)Read(tactical, name)).rectTransform);
                controls.Add((RectTransform)Read(awareness, "bagButton"));
            }
            controls.Add((RectTransform)Read(awareness, "mapButton"));
            var vehicle = Object.FindFirstObjectByType<AarisVehicleHUD>();
            if (vehicle != null)
            {
                var drive = (RectTransform)Read(vehicle, "driveBounds");
                if (drive.gameObject.activeInHierarchy) controls.Add(drive);
                if (driving)
                    foreach (var arrow in (AarisVehicleArrowButton[])Read(vehicle, "arrows"))
                        controls.Add((RectTransform)arrow.transform);
            }
            var feedback = motor.GetComponent<AarisCombatFeedbackHUD>();
            Require(feedback != null, "MOBILE_HP_HUD_MISSING");
            var hpRoot = (RectTransform)Read(feedback, "healthSafeRoot");
            var plate = hpRoot.Find("HP background").GetComponent<Image>();
            var hpText = (Text)Read(feedback, "healthText");
            Rect hp = ScreenBounds(plate.rectTransform);
            Require(plate.isActiveAndEnabled && hpText.isActiveAndEnabled && !plate.raycastTarget &&
                !hpText.raycastTarget && hpText.text.StartsWith("HP ", StringComparison.Ordinal) &&
                hp.xMin >= 65f && hp.xMax <= Screen.width - 30f &&
                hp.yMin >= 11f && hp.yMax <= Screen.height - 23f &&
                hp.Contains(ScreenBounds(hpText.rectTransform).center), "HP_READOUT_CLIPPED_OR_HIDDEN_" + stage);
            for (int i = 0; i < controls.Count; i++)
            {
                Rect a = ScreenBounds(controls[i]);
                Require(!a.Overlaps(hp), "HP_OVERLAPS_" + controls[i].name + " " + a + " " + hp);
                Require(a.xMin >= 65f && a.xMax <= Screen.width - 30f &&
                    a.yMin >= 11f && a.yMax <= Screen.height - 23f,
                    "CUTOUT_CLIPS_" + controls[i].name + " " + a);
                Require(a.width >= 56f && a.height >= 56f, "TOUCH_AREA_TOO_SMALL_" + controls[i].name);
                for (int j = 0; j < i; j++)
                    Require(!a.Overlaps(ScreenBounds(controls[j])), "HUD_OVERLAP_" + controls[i].name + "_" + controls[j].name);
            }
            Check(true, "Rendered controls clear the cutout, bottom HP readout and one another", stage + " " + Screen.width + "x" + Screen.height);
        }

        private static bool RunMobileVehicle()
        {
            switch (mobileVehicleStep)
            {
                case 0:
                    health.RestoreHealth(health.MaximumHealth);
                    hudDriver = motor.GetComponent<AarisVehicleSession>();
                    mobileVehicleHud = Object.FindFirstObjectByType<AarisVehicleHUD>();
                    mobileVehicleWorld = Object.FindFirstObjectByType<AarisVehicleWorld>();
                    Require(hudDriver != null && mobileVehicleHud != null && mobileVehicleWorld != null,
                        "NATIVE_VEHICLE_UI_REQUIRED");
                    StageMobileVehicle();
                    mobileDeadline = Time.unscaledTime + 30f;
                    mobileVehicleStep++;
                    return true;

                case 1:
                    Require(Time.unscaledTime < mobileDeadline, "PRODUCTION_HATCHBACK_DID_NOT_BECOME_READY");
                    if (hudCar == null)
                    {
                        if (!((bool[])Read(mobileVehicleWorld, "authoredBodyResolved"))[mobileCarTypeIndex])
                        {
                            Call(mobileVehicleWorld, "StartAuthoredBodyPrewarm", mobileCarTypeIndex);
                            return true;
                        }
                        if (!(bool)Call(mobileVehicleWorld, "Build", mobileCarRecord, mobileCarOrigin)) return true;
                        hudCar = (AarisVehicleMotor)Read(mobileCarRecord, "visible");
                        Require(hudCar != null, "PRODUCTION_HATCHBACK_MOTOR_REQUIRED");
                        ((IList)Read(mobileVehicleWorld, "plans")).Add(mobileCarRecord);
                        return true;
                    }
                    if (!hudCar.IsSafeToExit || !ApproachHudVehicle()) return true;
                    if (PresentationOnly) AarisNativePresentationIsolation.IncludeVisualHierarchy(hudCar.gameObject);
                    mobileVehicleStep++;
                    return true;

                case 2:
                    Require(Time.unscaledTime < mobileDeadline, "CONTEXT_DRIVE_BUTTON_DID_NOT_APPEAR");
                    var entry = ((GameObject)Read(mobileVehicleHud, "driveButton")).GetComponent<Button>();
                    if (!entry.isActiveAndEnabled) return true;
                    Check(hudDriver.CanEnter && !hudDriver.IsDriving && (bool)Read(mobileVehicleHud, "exitMode") == false,
                        "The production vehicle enables the local entry prompt on approach");
                    VerifyTouchLayout("vehicle entry", false);
                    RequestScreenshot("mobile-hud-drive");
                    mobileVehicleStep++;
                    return true;

                case 3:
                    Tap(((GameObject)Read(mobileVehicleHud, "driveButton")).GetComponent<Button>());
                    Check(hudDriver.IsDriving && !motor.isActiveAndEnabled, "Entry tap hands control to the native motor");
                    mobileDeadline = Time.unscaledTime + 13f;
                    mobileVehicleStep++;
                    return true;

                case 4:
                    Require(Time.unscaledTime < mobileDeadline, "PHYSICAL_CAR_DID_NOT_ACCELERATE");
                    hudDriver.SetSteering(1f, 0f);
                    if (hudDriver.DrivenCar.TotalSpeedMetresPerSecond < 1.2f) return true;
                    Check((bool)Read(mobileVehicleHud, "exitMode") && !AarisBattleHUD.IsVisible,
                        "Driving exposes Exit and hides on-foot touch controls");
                    VerifyTouchLayout("driving", true);
                    RequestScreenshot("mobile-hud-driving");
                    mobileVehicleStep++;
                    mobileDeadline = Time.unscaledTime + 22f;
                    return true;

                case 5:
                    hudDriver.SetSteering(0f, 0f);
                    Require(Time.unscaledTime < mobileDeadline, "DRIVING_EXIT_FAILED");
                    if (!hudDriver.TryEnterOrExit()) return true;
                    Check(!hudDriver.IsDriving && motor.isActiveAndEnabled, "Exit restores on-foot authority and releases the drive inputs");
                    PlacePlayer(naturalGroundPosition + Vector3.up * .1f);
                    ((IList)Read(mobileVehicleWorld, "plans")).Remove(mobileCarRecord);
                    Object.Destroy(hudCar.gameObject);
                    Object.Destroy(mobileVehicleTrack);
                    mobileVehicleStep++;
                    return true;

                default:
                    if (hudDriver.CanEnter) return true;
                    Check(!((GameObject)Read(mobileVehicleHud, "driveButton")).activeInHierarchy,
                        "The contextual vehicle control disappears when leaving the vehicle");
                    return false;
            }
        }

        private static void StageMobileVehicle()
        {
            var types = (Array)Read(mobileVehicleWorld, "vehicleTypes");
            mobileCarTypeIndex = -1;
            for (int i = 0; i < types.Length; i++)
                if ((string)Read(types.GetValue(i), "id") == "Hatchback") { mobileCarTypeIndex = i; break; }
            Require(mobileCarTypeIndex >= 0, "PRODUCTION_HATCHBACK_CATALOG_ENTRY_REQUIRED");

            // Route the original chassis, tyres, drive motor and HUD through a
            // repeatable native track away from match traffic and map scenery.
            Vector3 floor = naturalGroundPosition + Vector3.up * 65f;
            mobileVehicleTrack = new GameObject("QA Mobile HUD driving track", typeof(BoxCollider));
            mobileVehicleTrack.transform.position = floor - Vector3.up * .5f;
            mobileVehicleTrack.GetComponent<BoxCollider>().size = new Vector3(48f, 1f, 48f);
            PlacePlayer(floor + new Vector3(-6f, .08f, 0f));
            mobileCarOrigin = floor + Vector3.up * .74f;

            var assembly = typeof(AarisVehicleWorld).Assembly;
            object point = Activator.CreateInstance(assembly.GetType("Aaris.MapReview.AarisVehiclePoint", true), true);
            Set(point, "id", "qa-mobile-hud-track");
            mobileCarRecord = Activator.CreateInstance(assembly.GetType("Aaris.MapReview.AarisVehicleRecord", true), true);
            Set(mobileCarRecord, "point", point);
            Set(mobileCarRecord, "type", types.GetValue(mobileCarTypeIndex));
            Set(mobileCarRecord, "position", mobileCarOrigin);
            Set(mobileCarRecord, "rotation", Quaternion.identity);
        }

        private static bool ApproachHudVehicle()
        {
            Vector3 car = hudCar.transform.position;
            var directions = new[] { hudCar.transform.right, -hudCar.transform.right, -hudCar.transform.forward };
            foreach (Vector3 direction in directions)
            {
                Vector3 beside = car + direction * 2.8f;
                if (!Physics.Raycast(beside + Vector3.up, Vector3.down, out RaycastHit hit, 4f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                    hit.collider.transform.IsChildOf(hudCar.transform)) continue;
                Vector3 feet = hit.point + Vector3.up * .08f;
                if (!(bool)Call(hudDriver, "HasClearVehicleAccess", feet + Vector3.up * 1.1f,
                    car + Vector3.up * 1.1f, hudCar.transform)) continue;
                PlacePlayer(feet);
                Vector3 toward = car - feet;
                float yaw = Mathf.Atan2(toward.x, toward.z) * Mathf.Rad2Deg;
                Set(motor, "yaw", yaw);
                motor.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                motor.ResetCameraAfterVehicle();
                return true;
            }
            return false;
        }
    }
}
#endif
