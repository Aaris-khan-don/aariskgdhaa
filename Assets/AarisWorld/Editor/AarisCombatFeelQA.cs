#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Executes the production math and actual gun callbacks in an unsaved
    // Play Mode fixture. It is not a handset FPS/GLES/Vulkan certification.
    [InitializeOnLoad]
    public static class AarisCombatFeelQA
    {
        private const string Session = "AarisCombatFeelQA";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-combat-feel-qa");
        private static StringBuilder report;
        private static bool runtimeError;
        private static int warnings;
        private delegate void Spring(ref float value, ref float velocity, float recovery, float dt);
        private delegate float Fov(float baseline, AarisWeaponSpec spec);
        private delegate float Lens(float current, float target, bool aiming, float dt, ref float velocity);
        private delegate float Gap(float baseline, float stance, float speed, float ceiling, bool air, float bloom);
        private delegate bool Deal(Collider collider, float amount, GameObject attacker, Vector3? point, float multiplier);
        private delegate float NumberScale(float age, bool headshot);

        static AarisCombatFeelQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            Directory.CreateDirectory(Output);
            SessionState.SetFloat(Session + "Deadline", (float)EditorApplication.timeSinceStartup + 180f);
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Tested", false);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Exit", 1);
        }

        private static void Tick()
        {
            float deadline = SessionState.GetFloat(Session + "Deadline", 0f);
            if (deadline > 0f && EditorApplication.timeSinceStartup >= deadline)
            {
                Debug.LogError("Combat QA timed out waiting for Play Mode");
                SessionState.EraseFloat(Session + "Deadline");
                EditorApplication.Exit(1);
                return;
            }
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session, false);
                SessionState.EraseFloat(Session + "Deadline");
                EditorApplication.Exit(SessionState.GetInt(Session + "Exit", 1));
                return;
            }
            if (SessionState.GetBool(Session + "Start", false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Start", false);
                try
                {
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                    SessionState.SetBool(Session, true);
                    EditorApplication.isPlaying = true;
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                    SessionState.SetBool(Session + "Finish", true);
                    EditorApplication.isPlaying = false;
                }
                return;
            }
            if (!SessionState.GetBool(Session, false) || !EditorApplication.isPlaying ||
                Time.frameCount < 3 || SessionState.GetBool(Session + "Tested", false)) return;
            SessionState.SetBool(Session + "Tested", true);
            Test();
        }

        private static object Read(object target, string name) =>
            target.GetType().GetField(name, Private).GetValue(target);
        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, Private).SetValue(target, value);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Private).Invoke(target, args);
        private static void Check(bool pass, string label)
        {
            if (!pass) throw new InvalidOperationException(label);
            report.AppendLine("PASS " + label);
        }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static GameObject Child(GameObject root, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform, false);
            return child;
        }
        private static void Log(string text, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                runtimeError = true;
            if (type == LogType.Warning) warnings++;
        }

        private static void VerifyProductionMath()
        {
            Type math = typeof(AarisEquippedGun).Assembly.GetType("Aaris.MapReview.AarisCombatFeel", true);
            // Bind once: the repeated spring/GC checks invoke real compiled
            // production methods without reflection boxing in their hot loop.
            var spring = (Spring)Delegate.CreateDelegate(typeof(Spring), math.GetMethod("StepSpring", Static));
            var fov = (Fov)Delegate.CreateDelegate(typeof(Fov), math.GetMethod("AimFov", Static));
            var lens = (Lens)Delegate.CreateDelegate(typeof(Lens), math.GetMethod("AdvanceLens", Static));
            var gap = (Gap)Delegate.CreateDelegate(typeof(Gap), math.GetMethod("HipGap", Static));
            MethodInfo resolve = math.GetMethod("Resolve", Static);
            MethodInfo kick = math.GetMethod("RecoilKick", Static);
            string[] ids = { "SMG", "AssaultRifle", "BattleRifle", "Sniper", "DMR", "Shotgun", "Pistol" };
            var rates = new HashSet<float>();
            var patterns = new Vector2[ids.Length, 8];
            for (int weapon = 0; weapon < ids.Length; weapon++)
            {
                AarisWeaponSpec spec = AarisWeaponCatalog.Get(ids[weapon]);
                Check(spec != null && spec.Valid, ids[weapon] + " authored catalog loads");
                object profile = resolve.Invoke(null, new object[] { spec });
                float recovery = (float)Read(profile, "cameraRecovery");
                Check(rates.Add(recovery), ids[weapon] + " has distinct camera recovery");
                for (int shot = 0; shot < 8; shot++)
                {
                    Vector2 a = (Vector2)kick.Invoke(null, new object[] { profile, 1f, shot });
                    Vector2 b = (Vector2)kick.Invoke(null, new object[] { profile, 1f, shot });
                    Check(a == b && a.x >= 1f && a.x <= 1.25f && Mathf.Abs(a.y) <= .31f,
                        ids[weapon] + " bounded deterministic pattern " + shot);
                    patterns[weapon, shot] = a;
                }
                for (int previous = 0; previous < weapon; previous++)
                {
                    bool differs = false;
                    for (int shot = 0; shot < 8; shot++)
                        differs |= patterns[previous, shot] != patterns[weapon, shot];
                    Check(differs, ids[weapon] + " pattern differs from " + ids[previous]);
                }
                float expected = 2.75f, expectedVelocity = -1.1f;
                spring(ref expected, ref expectedVelocity, recovery, .6f);
                foreach (int hz in new[] { 30, 60, 120 })
                {
                    float value = 2.75f, velocity = -1.1f;
                    int steps = hz * 3 / 5;
                    for (int step = 0; step < steps; step++)
                        spring(ref value, ref velocity, recovery, 1f / hz);
                    Check(Mathf.Abs(value - expected) < .0001f &&
                        Mathf.Abs(velocity - expectedVelocity) < .001f,
                        ids[weapon] + " exact spring elapsed-time agreement at " + hz + " Hz");
                }
            }
            float x = 2f, v = -.7f;
            spring(ref x, ref v, 20f, 0f);
            Check(x == 2f && v == -.7f, "Paused spring preserves finite value and velocity");
            spring(ref x, ref v, 20f, .1f);
            Check(x > 0f && x < 2f && v < 0f, "Spring actually recovers instead of snapping to zero");
            spring(ref x, ref v, 20f, .35f);
            Check(Finite(x) && Finite(v) && x >= 0f && x < .01f, "Long-frame spring remains stable");
            for (int i = 0; i < 100; i++) spring(ref x, ref v, 20f, .01f);
            using (var allocation = new AarisCombatSoakAllocationScope())
            {
                allocation.Start();
                for (int i = 0; i < 10000; i++)
                {
                    x += .0001f;
                    spring(ref x, ref v, 20f, .01f);
                }
                AarisCombatSoakAllocationScope.Measurement observed = allocation.Stop();
                report.AppendLine("SPRING_GC_ALLOC_EVENTS=" + observed.events);
                report.AppendLine("SPRING_GC_BYTES=" + (allocation.ByteCounterSupported
                    ? observed.bytes.ToString(CultureInfo.InvariantCulture) : "UNAVAILABLE"));
                Check(observed.events == 0 && (!allocation.ByteCounterSupported || observed.bytes == 0),
                    "Calibrated native counter observes no allocations in warmed production spring delegate");
            }
            foreach (float baseline in new[] { 45f, 60f, 80f })
            {
                foreach (int power in new[] { 0, 1, 2, 4, 6 })
                {
                    var spec = new AarisWeaponSpec { scopePower = power, adsFov = 47f };
                    float actual = fov(baseline, spec);
                    float magnification = Mathf.Tan(baseline * .5f * Mathf.Deg2Rad) /
                        Mathf.Tan(actual * .5f * Mathf.Deg2Rad);
                    Check(Finite(actual) && actual > 0f && actual <= baseline &&
                        (power < 2 ? Mathf.Approximately(actual, Mathf.Min(47f, baseline)) :
                            Mathf.Abs(magnification - power) < .0001f),
                        "Optical geometry baseline=" + baseline + " tier=" + power);
                }
            }
            foreach (int power in new[] { 2, 4, 6 })
            {
                float target = fov(60f, new AarisWeaponSpec { scopePower = power });
                float reference = 0f;
                foreach (int hz in new[] { 10, 20, 30, 60, 90, 120 })
                {
                    float view = 60f, velocity = 0f;
                    bool monotone = true;
                    for (int step = 1; step <= hz; step++)
                    {
                        float next = lens(view, target, true, 1f / hz, ref velocity);
                        monotone &= Finite(next) && next <= view + .0001f && next >= target - .0001f;
                        view = next;
                        if (step == hz / 10)
                        {
                            if (hz == 10) reference = view;
                            float pausedVelocity = velocity;
                            monotone &= Mathf.Abs(view - reference) < .002f &&
                                lens(view, target, true, 0f, ref velocity) == view && pausedVelocity == velocity;
                            float reversal = lens(view, 60f, false, 1f / hz, ref pausedVelocity);
                            monotone &= reversal > view && reversal <= 60f;
                        }
                    }
                    monotone &= Mathf.Abs(view - target) < .0001f;
                    for (int step = 1; step <= hz; step++)
                    {
                        float next = lens(view, 60f, false, 1f / hz, ref velocity);
                        monotone &= Finite(next) && next >= view - .0001f && next <= 60.0001f;
                        view = next;
                    }
                    Check(monotone && Mathf.Abs(view - 60f) < .0001f,
                        "Monotone calibrated zoom, pause and reversal " + power + "x at " + hz + " Hz");
                }
            }
            float standing = gap(21f, 1f, 0f, 4.2f, false, 0f);
            float crouching = gap(21f, .78f, 0f, 4.2f, false, 0f);
            float prone = gap(21f, .55f, 0f, 4.2f, false, 0f);
            Check(prone < crouching && crouching < standing &&
                gap(21f, 1f, 4.2f, 4.2f, false, 0f) > standing &&
                gap(21f, 1f, 0f, 4.2f, true, 0f) > standing &&
                gap(21f, 1f, 0f, 4.2f, false, 5f) > standing,
                "Crosshair reflects stance, actual movement, air and accepted-shot bloom");
        }

        private static void VerifyLandingStick(GameObject root, AarisThirdPersonPlayer motor)
        {
            var area = new GameObject("Landing stick", typeof(RectTransform));
            area.transform.SetParent(root.transform, false);
            area.transform.localScale = Vector3.one * 1.5f;
            var stick = area.AddComponent<AarisOfflineDropStick>();
            stick.Build();
            var pointer = new PointerEventData(EventSystem.current) {
                pointerId = 37, position = new Vector2(160f, 160f) };
            stick.OnPointerDown(pointer);
            var readStick = typeof(AarisThirdPersonPlayer).GetMethod("FloatingStick", Static);
            foreach (float distance in new[] { 0f, 6f, 30f, 120f, 90f })
            {
                pointer.position = new Vector2(160f, 160f) + new Vector2(-.6f, .8f) * (1.5f * distance);
                stick.OnDrag(pointer);
                var sample = new Touch { fingerId = 37, position = pointer.position, phase = TouchPhase.Stationary };
                object[] args = { sample, Vector2.zero };
                Check((bool)Call(stick, "TryLandingOffset", args), "Held parachute contact survives touchdown");
                Call(motor, "ContinueAerialMove", sample, args[1]);
                Vector2 gui = (Vector2)Call(motor, "ToGUI", sample.position);
                Vector2 raw = (Vector2)readStick.Invoke(null, new object[] { gui, Read(motor, "stickOrigin") });
                Check((int)Read(motor, "moveFinger") == 37 &&
                    (new Vector2(raw.x, -raw.y) - stick.Value).sqrMagnitude < 1e-8f,
                    "Ground intent matches scaled canopy stick at " + distance);
            }
            Set(stick, "pressFrame", Time.frameCount - 1);
            foreach (TouchPhase phase in new[] { TouchPhase.Began, TouchPhase.Ended, TouchPhase.Canceled })
                Check(!(bool)Call(stick, "TryLandingOffset", new Touch { fingerId = 37, phase = phase },
                    Vector2.zero), "Reject stale steering on " + phase);
            Check(!(bool)Call(stick, "TryLandingOffset", new Touch { fingerId = 38, phase = TouchPhase.Moved },
                Vector2.zero), "A different thumb cannot inherit landing movement");
            stick.OnPointerUp(pointer);
            Call(motor, "ReadInput");
            Check((int)Read(motor, "moveFinger") == -1 && (Vector2)Read(motor, "moveInput") == Vector2.zero,
                "Missing steering contact clears before the first grounded step");
        }

        private static void VerifyAcceptedShots(GameObject root)
        {
            var floor = Child(root, "Physical floor");
            floor.transform.position = Vector3.down * .1f;
            floor.AddComponent<BoxCollider>().size = new Vector3(40f, .2f, 40f);
            var view = Child(root, "Combat feel camera");
            view.tag = "MainCamera";
            Camera camera = view.AddComponent<Camera>();
            camera.fieldOfView = 60f;
            view.AddComponent<AudioListener>();
            var actor = Child(root, "Combat feel shooter");
            var capsule = actor.AddComponent<CharacterController>();
            capsule.height = 1.8f; capsule.center = Vector3.up * .9f; capsule.radius = .3f;
            var motor = actor.AddComponent<AarisThirdPersonPlayer>();
            var actions = actor.AddComponent<AarisBattleActions>();
            var inventory = actor.AddComponent<AarisWeaponInventory>();
            Set(motor, "battle", actions); Set(motor, "weaponInventory", inventory);
            actor.AddComponent<AarisOfflineHealth>();
            var hud = actor.AddComponent<AarisCombatFeedbackHUD>();
            actor.transform.position = Vector3.zero;
            Physics.SyncTransforms();
            capsule.Move(Vector3.down * .05f);
            VerifyLandingStick(root, motor);
            var target = Child(root, "Physical target");
            target.transform.position = Vector3.forward * 5f;
            var box = target.AddComponent<BoxCollider>();
            box.size = new Vector3(1f, 1.8f, .4f); box.center = Vector3.up * .9f;
            var health = target.AddComponent<AarisOfflineHealth>();
            health.RestoreHealth(200f);
            camera.transform.position = new Vector3(0f, 1.45f, -1f);
            camera.transform.LookAt(target.transform.position + Vector3.up * 1.05f);
            var gunObject = Child(actor, "Configured automatic gun");
            gunObject.transform.localPosition = Vector3.up * 1.3f;
            var gun = gunObject.AddComponent<AarisEquippedGun>();
            AarisWeaponSpec smg = AarisWeaponCatalog.Get("SMG");
            gun.Configure(smg, 731u);
            Set(inventory, "equipped", gun); Set(inventory, "weaponRoot", gunObject.transform);
            actions.Equip(gun);
            Physics.SyncTransforms();
            Call(hud, "LateUpdate");
            var aimPoint = (Image)Read(hud, "aimPoint");
            var readySight = (Image)Read(hud, "readySight");
            Check(!inventory.Aiming && !actions.FireHeld && aimPoint.gameObject.activeInHierarchy &&
                !aimPoint.raycastTarget, "Equipping shows the aim point before any shot or ADS");
            int ammo = gun.Magazine;
            float healthBefore = health.CurrentHealth, shotTime = Time.time;
            uint seedBefore = (uint)Read(gun, "spreadSeed");
            Check(gun.TryFire(camera, actor), "Actual automatic round accepted");
            float kick = (float)Read(inventory, "visualRecoilDegrees");
            float bloom = (float)Read(hud, "shotBloom");
            float cameraKick = (float)Read(motor, "recoilPitchOffset");
            Check(kick > 0f && bloom > 0f && cameraKick > 0f &&
                gun.Magazine == ammo - 1 && health.CurrentHealth < healthBefore,
                "Accepted shot consumes ammo, damages collider and supplies all feedback");
            // A long preceding interval must not erase a brand new impulse
            // between the input callback and this frame's presentation.
            Call(motor, "AdvanceCameraRecovery", .12f);
            Call(inventory, "AdvanceViewRecovery", .12f, 36f);
            Call(hud, "AdvanceBloom", .12f);
            Check((float)Read(motor, "recoilPitchOffset") == cameraKick &&
                (float)Read(inventory, "visualRecoilDegrees") == kick &&
                (float)Read(hud, "shotBloom") == bloom,
                "First render preserves all three impulses even after a 120 ms interval");
            var due = typeof(AarisBattleActions).GetProperty("HasDueFireInput", Private);
            Set(actions, "fireHeld", true);
            Check(!(bool)due.GetValue(actions), "Held cooldown leaves time for streaming");
            VerifyConfirmedDamageNumbers(hud, actor, box);
            uint seedAfter = (uint)Read(gun, "spreadSeed");
            Check(seedAfter != seedBefore && !gun.TryFire(camera, actor) &&
                (uint)Read(gun, "spreadSeed") == seedAfter &&
                (float)Read(inventory, "visualRecoilDegrees") == kick &&
                (float)Read(hud, "shotBloom") == bloom,
                "Rejected cooldown shot changes neither RNG nor feedback");
            Set(gun, "nextFire", Time.time - .01f);
            Check((bool)due.GetValue(actions) && gun.Magazine == ammo - 1 &&
                (uint)Read(gun, "spreadSeed") == seedAfter, "PreUpdate sees a due held shot without firing");
            Set(actions, "fireHeld", false);
            Check(!(bool)due.GetValue(actions), "Released automatic input makes no reservation");
            Check(gun.TryFire(camera, actor) && Time.time == shotTime &&
                gun.Magazine == ammo - 2 && (int)Read(gun, "recoilShotIndex") == 2 &&
                (float)Read(inventory, "visualRecoilDegrees") > kick &&
                (float)Read(hud, "shotBloom") > bloom &&
                (float)Read(motor, "recoilPitchOffset") > cameraKick,
                "Two accepted same-frame rounds produce two distinct feedback impulses");
            kick = (float)Read(inventory, "visualRecoilDegrees");
            bloom = (float)Read(hud, "shotBloom");
            // Simulate the next frame without altering the real Unity clock.
            Set(motor, "recoilStepFrame", -1);
            Set(inventory, "viewStepFrame", -1);
            Set(hud, "bloomStepFrame", -1);
            float beforeRecovery = (float)Read(motor, "recoilPitchOffset");
            Call(motor, "AdvanceCameraRecovery", .033f);
            Call(inventory, "AdvanceViewRecovery", .033f, 36f);
            Call(hud, "AdvanceBloom", .033f);
            Check((float)Read(motor, "recoilPitchOffset") < beforeRecovery &&
                (float)Read(inventory, "visualRecoilDegrees") < kick &&
                (float)Read(hud, "shotBloom") < bloom, "All three effects recover on the following frame");
            kick = (float)Read(inventory, "visualRecoilDegrees");
            bloom = (float)Read(hud, "shotBloom");
            Check(gun.BeginReload() && !gun.TryFire(camera, actor) &&
                (float)Read(inventory, "visualRecoilDegrees") == kick &&
                (float)Read(hud, "shotBloom") == bloom,
                "Reload rejection creates no extra shot feedback");
            Call(inventory, "ResetCombatTransition");
            Check((float)Read(inventory, "visualRecoilDegrees") == 0f &&
                (float)Read(inventory, "visualKickback") == 0f &&
                (float)Read(motor, "recoilPitchOffset") == 0f &&
                (float)Read(motor, "recoilPitchVelocity") == 0f &&
                (float)Read(hud, "shotBloom") == 0f,
                "Weapon transition resets springs and bloom without changing ammo");
            Check(gun.Magazine == ammo - 2, "Visual reset preserves the physical weapon magazine");

            gun.Configure(AarisWeaponCatalog.Get("Sniper"), 732u);
            Call(hud, "LateUpdate");
            Check(!inventory.Aiming && !actions.FireHeld && readySight.gameObject.activeInHierarchy &&
                !readySight.raycastTarget, "Drawn scoped gun shows the compact optic without firing");
            Canvas.ForceUpdateCanvases();
            Mesh sightMesh = readySight.canvasRenderer.GetMesh();
            Check(sightMesh != null && sightMesh.vertexCount > 12, "Equipped sight has geometry before firing");
            bool light = false, dark = false, open = true;
            foreach (Color32 tint in sightMesh.colors32)
            {
                light |= tint.a > 180 && Mathf.Max(tint.r, tint.g, tint.b) > 180;
                dark |= tint.a > 180 && tint.r < 60 && tint.g < 60 && tint.b < 60;
            }
            foreach (Vector3 vertex in sightMesh.vertices)
                open &= vertex.sqrMagnitude > 14f * 14f;
            Check(light && dark && open, "Unfired optic has a high-contrast rim and clear centre");
            int cameras = Camera.allCamerasCount;
            int originalMask = camera.cullingMask & ~(1 << 12);
            camera.cullingMask = originalMask;
            inventory.ToggleAim();
            Call(motor, "PlaceCamera", true);
            Call(hud, "LateUpdate");
            float targetFov = (float)Read(motor, "weaponAimFov");
            float magnification = Mathf.Tan(30f * Mathf.Deg2Rad) /
                Mathf.Tan(targetFov * .5f * Mathf.Deg2Rad);
            var strokes = (Image[])Read(hud, "crosshair");
            var ring = (Image)Read(hud, "opticalRing");
            var label = (Text)Read(hud, "scopeText");
            bool detailed = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_DIR")) &&
                Environment.GetEnvironmentVariable("AARIS_COMPACT_HUD_QA") != "1";
            Check(inventory.Aiming && Mathf.Abs(magnification - 6f) < .0001f &&
                label.text == (detailed ? "6X ADS" : "") && label.gameObject.activeSelf == detailed &&
                ring.gameObject.activeSelf && !readySight.gameObject.activeSelf &&
                strokes[0].rectTransform.sizeDelta.y <= 1.5f &&
                (camera.cullingMask & (1 << 8)) == 0 &&
                Camera.allCamerasCount == cameras && camera.targetTexture == null,
                "Six-power ADS uses the sole camera, thin reticle and clear local-player layer");
            var contactDot = (Image)Read(hud, "lockDot");
            Check(contactDot.rectTransform.localScale.x * contactDot.rectTransform.rect.width <= 2f &&
                strokes[0].rectTransform.anchoredPosition.magnitude >= 7f,
                "Long-range contact dot and crosshair leave the target readable");
            float hipFov = camera.fieldOfView;
            camera.fieldOfView = targetFov;
            float initialYaw = (float)Read(motor, "yaw"), initialPitch = (float)Read(motor, "pitch");
            Vector2 pixels = new Vector2(.2f, -.15f) * Mathf.Max(Screen.height, 360);
            Vector2 expectedTurn = AarisThirdPersonPlayer.SwipeDegrees(pixels, Screen.height) / 6f;
            Call(motor, "Look", pixels);
            Check(Mathf.Abs((float)Read(motor, "pendingOrbitYaw") - expectedTurn.x) < .001f &&
                Mathf.Abs((float)Read(motor, "pendingOrbitPitch") + expectedTurn.y) < .001f,
                "Six-power horizontal and vertical drag scale together and carry the camera arm");
            Call(motor, "PlaceCamera", false);
            Check((float)Read(motor, "pendingOrbitYaw") == 0f && (float)Read(motor, "pendingOrbitPitch") == 0f,
                "Late camera pose consumes the complete swipe once");
            Set(motor, "yaw", initialYaw);
            Set(motor, "pitch", initialPitch);
            camera.fieldOfView = hipFov;
            Call(motor, "PlaceCamera", true);
            inventory.ToggleAim();
            Check(camera.cullingMask == originalMask && !inventory.Aiming &&
                (float)Read(motor, "sniperBreathBlend") == 0f,
                "Scope exit restores the player bit while preserving unrelated mask changes");
            VerifyOpticTravel(motor, camera, inventory, gun, box);
            VerifyRoundAndVehicleFeedback(root, actor, camera, inventory, gun, hud);
            VerifyWall(root, motor, camera);
            VerifyFireAndCover(root, motor, actions, gun);
            motor.ApplyWeaponRecoil(2f, .2f);
            Time.timeScale = 0f;
            Vector3 pausedCameraPosition = camera.transform.position;
            Quaternion pausedCameraRotation = camera.transform.rotation;
            Call(motor, "PlaceCamera", false);
            Check(camera.transform.position == pausedCameraPosition &&
                camera.transform.rotation == pausedCameraRotation &&
                Finite((float)Read(motor, "eyeHeightVelocity")),
                "Paused camera skips both SmoothDamp integrations without NaN");
            Call(inventory, "Update");
            Call(inventory, "NotifyAcceptedShot", gun, 1f);
            Check((float)Read(motor, "recoilPitchOffset") == 0f &&
                (float)Read(inventory, "visualRecoilDegrees") == 0f &&
                (float)Read(hud, "shotBloom") == 0f && !inventory.Aiming,
                "Pause clears prior feedback and refuses a new inventory impulse");
            Time.timeScale = 1f;
            gun.Configure(AarisWeaponCatalog.Get("Sniper"), 734u);
            inventory.ToggleAim();
            Call(motor, "PlaceCamera", true);
            Check(inventory.Aiming && (camera.cullingMask & (1 << 8)) == 0 &&
                (originalMask & (1 << 8)) != 0, "Scoped visibility active before motor suspension");
            motor.ApplyWeaponRecoil(2f, .2f);
            motor.enabled = false;
            Call(inventory, "Update");
            Check((float)Read(motor, "recoilPitchOffset") == 0f &&
                (float)Read(motor, "recoilPitchVelocity") == 0f &&
                (float)Read(inventory, "visualRecoilDegrees") == 0f &&
                camera.cullingMask == originalMask,
                "Suspended or defeated motor relinquishes recoil and optical visibility");
        }

        private static void VerifyRoundAndVehicleFeedback(GameObject root, GameObject actor,
            Camera camera, AarisWeaponInventory inventory, AarisEquippedGun gun, AarisCombatFeedbackHUD hud)
        {
            var target = Child(root, "Pellet and vehicle feedback rival");
            target.transform.position = actor.transform.position + new Vector3(.55f, 0f, 3f);
            var shape = target.AddComponent<BoxCollider>();
            shape.center = Vector3.up * .9f;
            shape.size = new Vector3(1.8f, 1.8f, .4f);
            var hp = target.AddComponent<AarisOfflineHealth>();
            target.AddComponent(typeof(AarisOfflineHealth).Assembly.GetType("Aaris.MapReview.AarisOfflineRival", true));
            Physics.SyncTransforms();
            camera.transform.LookAt(shape.bounds.center);
            Text[] pool = (Text[])Read(hud, "numbers");
            int slot = (int)Read(hud, "numberIndex");
            int hits = 0;
            hp.Damaged += (_, __, ___) => hits++;
            gun.Configure(AarisWeaponCatalog.Get("Shotgun"), 213u);
            float before = hp.CurrentHealth;
            Check(gun.TryFire(camera, actor) && hits > 1 && hp.CurrentHealth < before,
                "One shotgun discharge applied several real pellet impacts");
            int loss = Mathf.CeilToInt(before - hp.CurrentHealth - .0001f);
            Check((int)Read(hud, "numberIndex") == (slot + 1) % pool.Length &&
                pool[slot].isActiveAndEnabled && pool[slot].text == loss.ToString(CultureInfo.InvariantCulture),
                "Pellets share one visible label for actual loss " + loss);
            // A second discharge in this same rendered frame must not be
            // combined with the previous round on the very same victim.
            Set(gun, "nextFire", Time.time - .01f);
            int nextSlot = (slot + 1) % pool.Length;
            before = hp.CurrentHealth;
            int previousHits = hits;
            // Reuse a live label, as happens during rapid fire. Observe actual
            // uGUI layout invalidations, excluding activation of the pool slot.
            Text reused = pool[nextSlot];
            reused.gameObject.SetActive(true);
            reused.text = "888";
            int layoutChanges = 0;
            UnityEngine.Events.UnityAction countLayout = () => layoutChanges++;
            reused.RegisterDirtyLayoutCallback(countLayout);
            bool fired;
            try { fired = gun.TryFire(camera, actor); }
            finally { reused.UnregisterDirtyLayoutCallback(countLayout); }
            report.AppendLine($"PELLET_LABEL hits={hits - previousHits} layoutChanges={layoutChanges}");
            Check(layoutChanges == 1, "Only the final shotgun total dirties the live label layout");
            Check(fired && hits > previousHits + 1 &&
                (int)Read(hud, "numberIndex") == (nextSlot + 1) % pool.Length &&
                pool[slot].text == loss.ToString(CultureInfo.InvariantCulture) &&
                pool[nextSlot].text == Mathf.CeilToInt(before - hp.CurrentHealth - .0001f)
                    .ToString(CultureInfo.InvariantCulture),
                "Two same-frame shotgun discharges keep distinct totals");

            // Split a third group across bodies and interleave its impacts.
            // Use the real HP receiver so a pooled label cannot accidentally
            // include the other body's overkill or inherit its red digits.
            GameObject other = Child(root, "Split pellet receiver");
            other.transform.position = target.transform.position + Vector3.right * 1.25f;
            var second = other.AddComponent<BoxCollider>();
            second.center = Vector3.up * .9f;
            second.size = new Vector3(.45f, 1.8f, .4f);
            var otherHp = other.AddComponent<AarisOfflineHealth>();
            otherHp.ApplyDamage(otherHp.CurrentHealth - 4f, null);
            Physics.SyncTransforms();
            MethodInfo pellet = typeof(AarisEquippedGun).GetMethod("ApplyDamage", Static, null,
                new[] { typeof(Collider), typeof(float), typeof(GameObject), typeof(Vector3?),
                    typeof(uint), typeof(AarisWeaponSpec), typeof(float) }, null);
            bool Strike(BoxCollider receiver, float y) => (bool)pellet.Invoke(null, new object[] {
                receiver, 3f, actor, receiver.transform.position + Vector3.up * y, uint.MaxValue, null, 2f });
            slot = (int)Read(hud, "numberIndex");
            nextSlot = (slot + 1) % pool.Length;
            Check(Strike(shape, .8f) && Strike(second, 1.62f) && Strike(shape, .9f) &&
                otherHp.IsDead && pool[slot].text == "6" && pool[nextSlot].text == "4" &&
                pool[slot].color.g > .9f && pool[nextSlot].color.g < .12f &&
                (int)Read(hud, "numberIndex") == (nextSlot + 1) % pool.Length,
                "One split shot keeps body total and lethal headshot separate");
            other.SetActive(false);
            Call(inventory, "ResetCombatTransition");

            hp.ApplyDamage(hp.CurrentHealth - 23f, null);
            var car = Child(root, "Player impact feedback car");
            car.transform.position = target.transform.position - Vector3.forward * 2.2f;
            var vehicle = car.AddComponent<AarisVehicleMotor>();
            vehicle.Configure("QA", 25f, 1250f);
            var session = actor.AddComponent<AarisVehicleSession>();
            Set(vehicle, "driver", session);
            car.GetComponent<Rigidbody>().linearVelocity = Vector3.forward * 10f;
            slot = (int)Read(hud, "numberIndex");
            Call(vehicle, "TryApplyCharacterImpact", hp, 10f);
            Call(vehicle, "TryApplyCharacterImpact", hp, 10f);
            Check(hp.IsDead && hp.KillingAttacker == actor && pool[slot].isActiveAndEnabled &&
                pool[slot].text == "23" && (int)Read(hud, "numberIndex") == (slot + 1) % pool.Length,
                "Lethal bumper shows remaining 23 HP once and credits the driver");
            Set(vehicle, "driver", null);
            car.SetActive(false);
            target.SetActive(false);
            VerifyShotgunIce(root, actor, camera, gun, target.transform.position);
        }

        private static void VerifyShotgunIce(GameObject root, GameObject actor, Camera camera,
            AarisEquippedGun gun, Vector3 position)
        {
            var art = typeof(AarisGlooWallHealth).Assembly.GetType("Aaris.MapReview.AarisGlooWallVisuals", true);
            var ice = (GameObject)art.GetMethod("Create").Invoke(null, new object[] { "Pellet cover", false });
            ice.transform.SetParent(root.transform, true);
            ice.transform.position = position;
            var wall = ice.AddComponent<AarisGlooWallHealth>();
            wall.Initialize(600f, 90f);
            ice.SetActive(true);
            Physics.SyncTransforms();
            camera.transform.LookAt(ice.GetComponent<BoxCollider>().bounds.center);
            var shotgun = AarisWeaponCatalog.Get("Shotgun");
            gun.Configure(shotgun, 213u);
            var block = new MaterialPropertyBlock();
            var parts = ice.GetComponentsInChildren<Renderer>();
            Material blue = Resources.Load<Material>("AarisCombat/Materials/GlooWall-ArcticBlue");
            Material frost = Resources.Load<Material>("AarisCombat/Materials/GlooWall-FrostHighlight");
            bool hasBlue = false, hasFrost = false;
            foreach (var part in parts)
            foreach (var finish in part.sharedMaterials)
            {
                hasBlue |= finish == blue;
                hasFrost |= finish == frost;
            }
            Check(blue != null && frost != null && hasBlue && hasFrost,
                "Deployed cover uses both original ice finishes");
            Check((Material)art.GetField("solid", Static).GetValue(null) == null,
                "Fully authored cover does not allocate a fallback material");
            long initialTints = AarisGlooWallHealth.DamageTintCount;
            for (int shot = 1; shot <= 2; shot++)
            {
                Set(gun, "nextFire", Time.time - .01f);
                Check(gun.TryFire(camera, actor) &&
                    wall.CurrentHealth == 600f - shot * shotgun.pellets * shotgun.damage,
                    "All shotgun pellets immediately reduce wall HP");
                int passes = (int)Read(wall, "damageTintPasses");
                report.AppendLine($"ICE_PELLETS shot={shot} hp={wall.CurrentHealth} passes={passes}");
                Check(passes == shot, "One tint per discharge on a single wall");
                Check(AarisGlooWallHealth.DamageTintCount - initialTints == shot,
                    "The soak sees exactly one completed tint per shot");
                foreach (var part in parts)
                {
                    var layers = part.sharedMaterials;
                    for (int layerIndex = 0; layerIndex < layers.Length; layerIndex++)
                    {
                        part.GetPropertyBlock(block, layerIndex);
                        Color expected = layers[layerIndex].color * Color.Lerp(Color.white,
                            new Color(1f, .53f, .48f), 1f - wall.CurrentHealth / 600f);
                        Check(block.GetColor("_BaseColor") == expected && block.GetColor("_Color") == expected,
                            "Each ice layer reflects the last pellet before TryFire returns");
                    }
                }
            }
            wall.Initialize(600f, 90f);
            foreach (var part in parts)
            {
                int layerCount = part.sharedMaterials.Length;
                for (int layerIndex = 0; layerIndex < layerCount; layerIndex++)
                {
                    part.GetPropertyBlock(block, layerIndex);
                    Check(block.isEmpty, "Reused wall clears every damaged layer");
                }
            }
            wall.ApplyDamage(20f, actor);
            Check(wall.CurrentHealth == 580f && (int)Read(wall, "damageTintPasses") == 3,
                "Non-pellet damage applies its tint immediately");
            wall.Initialize(15f, 90f);
            Set(gun, "nextFire", Time.time - .01f);
            Check(gun.TryFire(camera, actor) && wall.CurrentHealth == 0f &&
                !(bool)Read(wall, "initialized") && (int)Read(wall, "damageTintPasses") == 3,
                "Lethal pellet retires cover immediately without a stale tint");
            Check(AarisGlooWallHealth.DamageTintCount - initialTints == 3,
                "Direct damage counts once, reuse and lethal pellets add no tint");
            ice.SetActive(false);
        }

        private static void VerifyOpticTravel(AarisThirdPersonPlayer motor, Camera camera,
            AarisWeaponInventory inventory, AarisEquippedGun gun, BoxCollider box)
        {
            Set(motor, "yaw", 0f);
            Set(motor, "pitch", 0f);
            Set(motor, "cameraVelocity", Vector3.zero);
            Vector3 oldPosition = box.transform.position;
            box.transform.position = motor.transform.position + new Vector3(.55f, 0f, 5f);
            Physics.SyncTransforms();
            Transform view = camera.transform;
            var lens = (Lens)Delegate.CreateDelegate(typeof(Lens), typeof(AarisEquippedGun).Assembly
                .GetType("Aaris.MapReview.AarisCombatFeel", true).GetMethod("AdvanceLens", Static));
            int originalMask = camera.cullingMask;
            foreach (string id in new[] { "SMG", "AssaultRifle", "DMR", "Sniper" })
            {
                gun.Configure(AarisWeaponCatalog.Get(id), 805u);
                Call(motor, "PlaceCamera", true);
                Check(box.Raycast(new Ray(view.position, view.forward), out RaycastHit aim, 12f),
                    id + " hip sight starts over the near target");
                inventory.ToggleAim();
                float fov = (float)Read(motor, "weaponAimFov");
                Call(motor, "PlaceCamera", true);
                Vector3 eye = motor.transform.position + Vector3.up * (float)Read(motor, "smoothedEyeHeight");
                Vector3 arm = view.position - eye;
                float miss = Vector3.Cross(view.forward, aim.point - view.position).magnitude;
                Check(arm.z > .08f && arm.z < .16f && Mathf.Abs(arm.x) < .10f &&
                    Mathf.Abs(arm.y) < .01f && (camera.cullingMask & (1 << 8)) == 0 && miss < .015f,
                    id + " sight clears the body and preserves a five-metre point within 15 mm");
                foreach (float dt in new[] { 1f / 15, 1f / 30, 1f / 60, 1f / 120 })
                {
                    camera.fieldOfView = 60f;
                    float v = 0f;
                    float rendered = lens(60f, fov, true, dt, ref v);
                    float expected = Mathf.Tan(rendered * .5f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad);
                    float actual = (float)Call(motor, "SwipeLookScale", dt);
                    Check(Mathf.Abs(actual - expected) < .0001f && (float)Read(motor, "lensVelocity") == 0f,
                        id + " drag matches this frame's zoom without advancing the spring at " + Mathf.RoundToInt(1f / dt));
                }
                inventory.ToggleAim();
                Call(motor, "PlaceCamera", true);
                Check(camera.cullingMask == originalMask && view.position.z < eye.z - 4f,
                    id + " lowering sight restores the full orbit and player layer");
                float range = gun.Spec.rangeMetres - 6f;
                box.transform.position = motor.transform.position + new Vector3(.55f, 0f, range);
                Physics.SyncTransforms();
                Check(box.Raycast(new Ray(view.position, view.forward), out RaycastHit distant, range + 6f),
                    id + " hip sight starts on the distant target");
                inventory.ToggleAim();
                Call(motor, "PlaceCamera", true);
                Check(Vector3.Cross(view.forward, distant.point - view.position).magnitude < .025f,
                    id + " holds the original aim point near maximum range within 25 mm");
                // Reopen before a single orbit frame can take place.
                inventory.ToggleAim();
                inventory.ToggleAim();
                Call(motor, "PlaceCamera", true);
                Check(Vector3.Cross(view.forward, distant.point - view.position).magnitude < .025f,
                    id + " rapid re-entry does not add a second shoulder correction");
                inventory.ToggleAim();
                Call(motor, "PlaceCamera", true);
                box.transform.position = motor.transform.position + new Vector3(.55f, 0f, 5f);
                Physics.SyncTransforms();
            }
            box.transform.position = oldPosition;
            Physics.SyncTransforms();
        }

        private static void VerifyWall(GameObject root, AarisThirdPersonPlayer motor, Camera camera)
        {
            var wall = motor.gameObject.AddComponent<AarisOfflineGlooWall>();
            Transform view = camera.transform;
            // Face away from the physical target and sweep through both old
            // cutoff distances, down to the player's feet on the native floor.
            float previous = float.PositiveInfinity;
            int count = wall.Count;
            var button = Child(root, "Wall control").AddComponent<AarisGlooTouchButton>();
            button.Bind(wall);
            var pointer = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current)
                { pointerId = 17, delta = new Vector2(18f, 4f) };
            button.OnPointerDown(pointer);
            button.OnInitializePotentialDrag(pointer);
            float yaw = (float)Read(motor, "yaw");
            pointer.pointerId = 18;
            button.OnDrag(pointer);
            button.OnPointerUp(pointer);
            Check(wall.Aiming && (float)Read(motor, "yaw") == yaw, "Another finger cannot steer or release cover");
            pointer.pointerId = 17;
            button.OnDrag(pointer);
            Check((float)Read(motor, "yaw") == yaw, "A repeated delta at rest cannot turn cover");
            pointer.position += pointer.delta;
            pointer.delta = Vector2.zero;
            button.OnDrag(pointer);
            Check(!pointer.useDragThreshold && (float)Read(motor, "yaw") != yaw,
                "A coalesced move with a zero reported delta still steers the preview");
            Set(button, "pressFrame", Time.frameCount - 1);
            pointer.position = new Vector2(400f, 80f);
            button.OnPointerDown(pointer);
            Check((Vector2)Read(button, "lastAimPosition") == pointer.position && wall.Aiming &&
                (int)Read(button, "pressFrame") == Time.frameCount && wall.Count == count,
                "A recycled touch starts a fresh preview without spending the abandoned wall");
            button.OnPointerUp(pointer);
            Check(!wall.Aiming && wall.Count == count && !(bool)Read(wall, "releaseAfterLook"),
                "An orphaned touch release cannot spend or queue a wall");
            pointer.pointerId = UnityEngine.EventSystems.PointerInputModule.kMouseLeftId;
            pointer.delta = new Vector2(18f, 4f);
            button.OnPointerDown(pointer);
            button.OnCancel(pointer);
            button.OnPointerUp(pointer);
            Check(!wall.Aiming && wall.Count == count, "Cancel followed by release spends nothing");
            // uGUI Up runs before the motor places its camera. Releasing
            // during a drag must not deploy against the previous frame.
            Call(motor, "PlaceCamera", true);
            Set(motor, "fireDragFrame", -1);
            button.OnPointerDown(pointer);
            pointer.position += pointer.delta;
            button.OnDrag(pointer);
            button.OnPointerUp(pointer);
            Check(wall.Aiming && (bool)Read(wall, "releaseAfterLook") && wall.Count == count,
                "Dragging release reserves the current frame's final camera pose");
            wall.CancelAim();
            Call(wall, "LateUpdate");
            Check(wall.Count == count && !(bool)Read(wall, "releaseAfterLook"),
                "Cancellation safely drops an in-flight placement");
            Call(motor, "PlaceCamera", true);
            for (int pitch = -24; pitch <= 60; pitch++)
            {
                view.rotation = Quaternion.Euler(pitch, 180f, 0f);
                view.position = motor.transform.position + Vector3.up * 1.45f +
                    view.right * .55f - view.forward * 4.2f;
                if (!wall.Aiming) wall.BeginAim();
                else Call(wall, "UpdatePlacement");
                Vector3 offset = wall.PlacementPoint - motor.transform.position;
                offset.y = 0f;
                float distance = offset.magnitude;
                if (!wall.PlacementValid || distance < 2.299f || distance > 10.001f ||
                    distance > previous + .001f || (pitch > -24 && previous - distance > .4f) ||
                    Mathf.Abs(Vector3.Dot(offset, view.right) - .55f) > .005f)
                    throw new InvalidOperationException("Unstable wall at pitch " + pitch + ", distance " + distance);
                previous = distance;
            }
            Check(previous < 2.31f, "85 shoulder poses stay centered, monotone and within placement limits");
            var blocker = Child(root, "Late deployment blocker");
            blocker.transform.position = wall.PlacementPoint + Vector3.up;
            blocker.AddComponent<BoxCollider>();
            Physics.SyncTransforms();
            wall.ReleaseAndDeploy();
            Check(wall.Count == count && !wall.Aiming, "Late obstacle vetoes release without spending a wall");
            blocker.SetActive(false);
            Physics.SyncTransforms();
            wall.BeginAim();
            Vector3 expected = wall.PlacementPoint;
            wall.ReleaseAndDeploy();
            var cover = Object.FindFirstObjectByType<AarisGlooWallHealth>();
            Check(cover != null && wall.Count == count - 1 && cover.transform.position == expected &&
                cover.transform.Find("VisualRoot").localScale.y >= .89f &&
                cover.GetComponent<BoxCollider>().size.y >= 2.29f,
                "Cover is visible and solid at the preview location on its first frame");
            cover.transform.SetParent(root.transform, true);
            cover.gameObject.SetActive(false);

            // A separate throw, with a real swipe and the production order
            // pointer up -> motor LateUpdate -> cover LateUpdate.
            wall.AddWalls(1);
            Set(wall, "nextDeployment", -1f);
            Set(motor, "fireDragFrame", -1);
            Set(motor, "yaw", 245f);
            Set(motor, "pitch", 12f);
            Call(motor, "PlaceCamera", true);
            Physics.SyncTransforms();
            button.OnPointerDown(pointer);
            Vector3 beforeDrag = wall.PlacementPoint;
            pointer.delta = Vector2.right * (.42f * Mathf.Max(360, Screen.height));
            pointer.position += pointer.delta;
            button.OnDrag(pointer);
            button.OnPointerUp(pointer);
            int frame = Time.frameCount;
            Call(motor, "LateUpdate");
            Call(wall, "LateUpdate");
            var turnedCover = Object.FindFirstObjectByType<AarisGlooWallHealth>();
            Vector3 right = Vector3.Cross(Vector3.up, view.forward).normalized;
            float shoulder = Mathf.Clamp(Vector3.Dot(view.position - motor.transform.position, right), -.8f, .8f);
            Check(turnedCover != null && Time.frameCount == frame && !wall.Aiming && wall.Count == count - 1 &&
                (turnedCover.transform.position - beforeDrag).sqrMagnitude > .09f &&
                Mathf.Abs(Vector3.Dot(turnedCover.transform.position - motor.transform.position, right) - shoulder) < .01f,
                "Swipe release deploys once on the final camera ray before the same frame renders");
            turnedCover.transform.SetParent(root.transform, true);
        }

        private static void VerifyFireAndCover(GameObject root, AarisThirdPersonPlayer motor,
            AarisBattleActions actions, AarisEquippedGun gun)
        {
            var wall = motor.GetComponent<AarisOfflineGlooWall>();
            var tactical = motor.gameObject.AddComponent<AarisOfflineTacticalHUD>();
            Call(tactical, "Start");
            var wallButton = (AarisGlooTouchButton)Read(tactical, "wallTouch");
            var hud = Child(root, "Battle controls").AddComponent<AarisBattleHUD>();
            Call(hud, "Build", motor, actions);
            AarisHudButton Button(string name) => hud.transform.Find(
                "Mobile Battle Canvas/Safe Area/HUD " + name).GetComponent<AarisHudButton>();
            var fire = Button("Fire");
            var left = Button("Left Fire");
            var crouch = Button("Crouch");
            PointerEventData Finger(int id) => new PointerEventData(EventSystem.current) { pointerId = id };
            var trigger = Finger(31);
            var stance = Finger(32);
            // The classic input module requires a real native Ended sample
            // for positive wall IDs. Use its mouse ID for a valid synthetic up.
            var cover = Finger(PointerInputModule.kMouseLeftId);
            wall.AddWalls(2);
            Set(wall, "nextDeployment", -1f);
            Set(motor, "yaw", 90f);
            Set(motor, "pitch", 12f);
            Set(motor, "fireDragFrame", -1);
            Call(motor, "PlaceCamera", true);
            gun.Configure(AarisWeaponCatalog.Get("SMG"), 729u);
            actions.Equip(gun);
            int ammo = gun.Magazine, stock = wall.Count;
            fire.OnPointerDown(trigger);
            crouch.OnPointerDown(stance);
            crouch.OnPointerUp(stance);
            Call(actions, "AdvanceStanceTransition", .05f);
            Check(actions.FireHeld && actions.Stance == AarisBattleActions.PlayerStance.Crouching &&
                motor.GetComponent<CharacterController>().height < 1.8f, "Fire continues through crouch");
            crouch.OnPointerDown(stance);
            crouch.OnPointerUp(stance);
            Call(actions, "AdvanceStanceTransition", .1f);
            bool stood = !actions.IsStanceTransitioning &&
                actions.MovementStance == AarisBattleActions.PlayerStance.Standing;

            wallButton.OnPointerDown(cover);
            bool shared = actions.FireHeld && wall.Aiming;
            // The wall finger arrives first. It must not steal a real Fire drag.
            cover.position += Vector2.left * 8f;
            wallButton.OnDrag(cover);
            bool exact = true;
            foreach (Vector2 direction in new[] { Vector2.right, Vector2.up, Vector2.left, Vector2.down,
                Vector2.one, -Vector2.one, new Vector2(-1f, 1f), new Vector2(1f, -1f) })
            {
                float yaw = (float)Read(motor, "yaw"), pitch = (float)Read(motor, "pitch");
                Vector2 pixels = direction * 7f;
                trigger.position += pixels;
                fire.OnDrag(trigger);
                fire.OnDrag(trigger);
                Vector2 turn = AarisThirdPersonPlayer.SwipeDegrees(pixels, Screen.height);
                exact &= Mathf.Abs((float)Read(motor, "yaw") - yaw - turn.x) < .001f &&
                    Mathf.Abs((float)Read(motor, "pitch") - pitch + turn.y) < .001f;
            }
            Call(motor, "ReadInput");
            Call(motor, "LateUpdate");
            Call(wall, "LateUpdate");
            Check(shared && actions.FireHeld && gun.Magazine == ammo - 1 &&
                wall.PlacementValid && wall.Count == stock, "A held trigger fires once during a valid preview");
            Check(exact && Mathf.Abs((float)Read(motor, "yaw") - 90f) < .001f,
                "Eight fire directions win over wall drag with no replay or drift");
            Check(stood, "Short crouch reversal returns to standing within 100 ms during fire");

            // Release can be dispatched before the last fire movement.
            Vector3 oldPoint = wall.PlacementPoint;
            wallButton.OnPointerUp(cover);
            Check(wall.Aiming && wall.Count == stock, "Shared release waits for the final fire camera");
            trigger.position += Vector2.right * (.25f * Mathf.Max(360, Screen.height));
            fire.OnDrag(trigger);
            Call(motor, "LateUpdate");
            Call(wall, "LateUpdate");
            wallButton.OnPointerUp(cover);
            Check(actions.FireHeld && !wall.Aiming && wall.Count == stock - 1 &&
                (oldPoint - wall.PlacementPoint).sqrMagnitude > .09f && gun.Magazine == ammo - 1,
                "A single wall follows the last swipe without restarting the gun cooldown");
            fire.OnPointerUp(trigger);
            Check(!actions.FireHeld, "Lifting Fire after placement ends the burst");

            Set(wall, "nextDeployment", -1f);
            Set(motor, "fireDragFrame", -1);
            left.OnPointerDown(trigger);
            wallButton.OnPointerDown(cover);
            float before = (float)Read(motor, "yaw");
            cover.position += Vector2.right * 9f;
            wallButton.OnDrag(cover);
            Call(motor, "ReadInput");
            float turned = (float)Read(motor, "yaw");
            Call(motor, "ReadInput");
            Check(turned > before && (float)Read(motor, "yaw") == turned && actions.FireHeld,
                "A resting trigger lets the wall finger steer once");
            var second = Finger(33);
            fire.OnPointerDown(second);
            Check(wall.Aiming && !(bool)Read(wall, "releaseAfterLook") && actions.FireHeld,
                "Handing off to the other trigger does not confirm a held wall");
            fire.OnPointerUp(second);
            wallButton.OnCancel(cover);
            wallButton.OnPointerUp(cover);
            Check(actions.FireHeld && !wall.Aiming && wall.Count == stock - 1,
                "Canceling cover neither spends a wall nor releases left Fire");
            left.OnCancel(trigger);
            Check(!actions.FireHeld, "A canceled Fire touch cannot leave a stuck trigger");

            // Advance shot deadlines and the frame budget without moving Unity's clock.
            void LateFrame()
            {
                Set(actions, "automaticShotFrame", -1);
                Set(actions, "nextAttack", Time.time - 1f);
                Set(gun, "nextFire", Time.time - 1f);
            }
            int rounds = gun.Magazine;
            LateFrame();
            fire.OnPointerDown(trigger);
            Check((bool)Read(actions, "touchShotQueued"), "Press queued before weapon suspension");
            gun.enabled = false;
            fire.OnPointerUp(trigger);
            gun.enabled = true;
            Call(actions, "FireAfterCamera");
            Check(!actions.FireHeld && gun.Magazine == rounds && !(bool)Read(actions, "touchShotQueued"),
                "Reenabling a weapon cannot replay a touch released while disabled");
            LateFrame();
            fire.OnPointerDown(trigger);
            fire.OnPointerUp(trigger);
            Call(actions, "FireAfterCamera");
            Check(!actions.FireHeld && gun.Magazine == rounds - 1 &&
                (float)Read(gun, "nextFire") > Time.time,
                "A released touch fires once after camera placement and keeps its cooldown");
            LateFrame();
            left.OnPointerDown(trigger);
            Call(actions, "FireAfterCamera");
            Check(actions.FireHeld && gun.Magazine == rounds - 2 &&
                (float)Read(gun, "nextFire") > Time.time,
                "A new trigger press cannot spend idle time after a released tap");
            LateFrame();
            Call(actions, "FireAfterCamera");
            Check(gun.Magazine == rounds - 4, "A held burst still catches up by at most two rounds");
            left.OnPointerUp(trigger);

            fire.OnPointerDown(trigger);
            wallButton.OnPointerDown(cover);
            wallButton.OnPointerUp(cover);
            Call(hud, "OnApplicationFocus", false);
            Call(tactical, "OnApplicationFocus", false);
            Call(wall, "LateUpdate");
            Check(!actions.FireHeld && !wall.Aiming && wall.Count == stock - 1,
                "Focus loss cancels both held fire and a deferred placement");

            // Return to the same gun with less than one retry interval left.
            // A premature TryFire used to move the trigger past the gun's deadline.
            var inventory = motor.GetComponent<AarisWeaponInventory>();
            LateFrame();
            float ready = Time.time + .010f;
            Set(gun, "nextFire", ready);
            Check(inventory.ToggleFists() && !actions.IsArmed &&
                (float)Read(actions, "nextAttack") == 0f && inventory.ToggleFists() &&
                actions.IsArmed, "Fists have no inherited weapon delay");
            int beforeTap = gun.Magazine;
            fire.OnPointerDown(trigger);
            fire.OnPointerUp(trigger);
            Call(actions, "FireAfterCamera");
            Check(gun.Magazine == beforeTap && (bool)Read(actions, "touchShotQueued") &&
                (float)Read(actions, "nextAttack") == ready &&
                (float)Read(gun, "nextFire") == ready,
                "A re-equipped gun keeps the buffered tap and its exact remaining cooldown");
            // Advance both deadlines to the current frame without advancing Unity time.
            Set(actions, "nextAttack", Time.time);
            Set(gun, "nextFire", Time.time);
            Call(actions, "FireAfterCamera");
            Call(actions, "FireAfterCamera");
            Check(gun.Magazine == beforeTap - 1 && !actions.FireHeld &&
                !(bool)Read(actions, "touchShotQueued"),
                "A released tap fires once on the first eligible camera update");

            // A WALL confirmation stays physically down on the same Fire
            // button as the next trigger. It must never own that trigger's aim.
            Set(wall, "nextDeployment", -1f);
            Set(motor, "fireDragFrame", -1);
            wall.AddWalls(1);
            wallButton.OnPointerDown(cover);
            Check(wall.Aiming, "WALL opens before the confirmation press");
            var confirm = Finger(41);
            fire.OnPointerDown(confirm);
            Call(wall, "LateUpdate");
            wallButton.OnPointerUp(cover);
            Check(!wall.Aiming && !actions.FireHeld, "WALL confirmation alone cannot fire");
            int afterConfirmation = gun.Magazine;
            float startYaw = (float)Read(motor, "yaw");
            var shooter = Finger(42);
            shooter.position = Vector2.right * 120f;
            fire.OnPointerDown(shooter);
            confirm.position += Vector2.left * 40f;
            fire.OnDrag(confirm);
            Check(actions.FireHeld && (float)Read(motor, "yaw") == startYaw,
                "Confirmation travel cannot move a fresh trigger");
            Vector2 step = Vector2.right * 6f;
            for (int i = 0; i < 12; i++)
            {
                shooter.position += step;
                fire.OnDrag(shooter);
                fire.OnDrag(shooter);
            }
            float expectedYaw = AarisThirdPersonPlayer.SwipeDegrees(step * 12f, Screen.height).x;
            float actualYaw = (float)Read(motor, "yaw") - startYaw;
            Check(Mathf.Abs(actualYaw - expectedYaw) < .001f,
                $"Held confirmation and 72 px of Fire drag, yaw {actualYaw} expected {expectedYaw}");
            var replacement = Finger(43);
            fire.OnPointerDown(replacement);
            replacement.position += Vector2.left * 25f;
            fire.OnDrag(replacement);
            fire.OnPointerUp(shooter);
            replacement.position += step;
            fire.OnDrag(replacement);
            Check(actions.FireHeld && Mathf.Abs((float)Read(motor, "yaw") - startYaw -
                expectedYaw - AarisThirdPersonPlayer.SwipeDegrees(step, Screen.height).x) < .001f,
                "Only new movement from the next live trigger steers after handoff");
            fire.OnPointerUp(replacement);
            fire.OnPointerUp(confirm);
            Check(!actions.FireHeld && gun.Magazine == afterConfirmation,
                "Aim handoff cannot keep Fire held or spend extra rounds");

            VerifyTwoThumbAim(motor, actions, fire, left);

            // The preceding equipment and handoff tests changed recoil and
            // yaw without a camera update. Present that pose before comparing
            // the next two real LateUpdate directions against it.
            Call(motor, "PlaceCamera", true);
            float startPitch = (float)Read(motor, "pitch") - (float)Read(motor, "recoilPitchOffset");
            Check(Mathf.Abs(motor.AimCamera.transform.forward.y + Mathf.Sin(startPitch * Mathf.Deg2Rad)) < .001f,
                "The fire reversal starts on the current motor pitch");

            // Replay two aim contacts in one Play Mode tick. The dedicated
            // look thumb pans horizontally with a slight opposing wobble.
            // Alternate missing and duplicate uGUI callbacks on both buttons.
            foreach (var button in new[] { fire, left })
            {
                LateFrame();
                Set(motor, "lookFinger", 49);
                Set(motor, "fireDragFrame", -1);
                var contact = Finger(50);
                contact.position = new Vector2(300f, 180f);
                button.OnPointerDown(contact);
                int magazine = gun.Magazine;
                float rise = Mathf.Max(360, Screen.height) * .10f;
                foreach (float dy in new[] { rise, -rise })
                {
                    float yaw = (float)Read(motor, "yaw"), pitch = (float)Read(motor, "pitch");
                    float forwardY = motor.AimCamera.transform.forward.y;
                    contact.position += new Vector2(1f, dy);
                    if (dy < 0f) button.OnDrag(contact);
                    var sample = new Touch { fingerId = contact.pointerId, phase = TouchPhase.Moved,
                        position = contact.position, deltaPosition = Vector2.zero };
                    Call(button, "ReconcileFireMotion", sample);
                    button.OnDrag(contact);
                    Call(motor, "ApplyTouchLook", new Vector2(8f, -Mathf.Sign(dy)));
                    Call(motor, "ApplyTouchLook", Vector2.zero);
                    Vector2 turn = AarisThirdPersonPlayer.SwipeDegrees(new Vector2(8f, dy), Screen.height);
                    Check(actions.FireHeld && Mathf.Abs((float)Read(motor, "yaw") - yaw - turn.x) < .001f &&
                        Mathf.Abs((float)Read(motor, "pitch") - pitch + turn.y) < .001f,
                        button.name + " applies the pan and vertical correction exactly once, dy=" + dy);
                    Call(motor, "LateUpdate");
                    Check((motor.AimCamera.transform.forward.y - forwardY) * dy > 0f &&
                        gun.Magazine == magazine - 1, button.name + " follows the correction during fire");
                }
                button.OnPointerUp(contact);
                Set(motor, "lookFinger", -1);
                Check(!actions.FireHeld, button.name + " releases after vertical reversal");
            }
        }

        // Feed the same cached touch snapshot used by the Android motor after
        // the real HUD callbacks. No sensor or Input module is installed here.
        private static void VerifyTwoThumbAim(AarisThirdPersonPlayer motor, AarisBattleActions actions,
            AarisHudButton right, AarisHudButton left)
        {
            var type = typeof(AarisHudButton);
            var touches = (Touch[])type.GetField("frameTouches", Static).GetValue(null);
            var frame = type.GetField("sampledFrame", Static);
            var count = type.GetField("sampledCount", Static);
            var oldFrame = frame.GetValue(null);
            var oldCount = count.GetValue(null);
            var saved = touches[0];
            int oldFinger = (int)Read(motor, "lookFinger");
            Vector2 oldPosition = (Vector2)Read(motor, "lastLookPosition");
            try
            {
                frame.SetValue(null, Time.frameCount);
                count.SetValue(null, 1);
                foreach (var button in new[] { right, left })
                {
                    var trigger = new PointerEventData(EventSystem.current) { pointerId = 71 };
                    Set(motor, "fireDragFrame", -1);
                    button.OnPointerDown(trigger);
                    void Drag(Vector2 fire, Vector2 pan, Vector2 expected, TouchPhase phase)
                    {
                        float pitch = (float)Read(motor, "pitch"), yaw = (float)Read(motor, "yaw");
                        Set(motor, "lookFinger", 72);
                        Set(motor, "lastLookPosition", Vector2.zero);
                        touches[0] = new Touch { fingerId = 72, phase = phase, position = pan };
                        trigger.position += fire;
                        button.OnDrag(trigger);
                        button.OnDrag(trigger);
                        Call(motor, "ReadPointerInput", 1);
                        Vector2 degrees = AarisThirdPersonPlayer.SwipeDegrees(expected, Screen.height);
                        float actualPitch = pitch - (float)Read(motor, "pitch");
                        Check(actions.FireHeld && Mathf.Abs(actualPitch - degrees.y) < .001f &&
                            Mathf.Abs((float)Read(motor, "yaw") - yaw - degrees.x) < .001f,
                            $"{button.name} {phase} with second thumb, vertical {actualPitch} expected {degrees.y}");
                    }
                    Drag(new Vector2(1, 36), new Vector2(12, -1), new Vector2(12, 36), TouchPhase.Moved);
                    Drag(new Vector2(-1, -36), new Vector2(-12, 1), new Vector2(-12, -36), TouchPhase.Moved);
                    Drag(Vector2.up, Vector2.down * 7f, Vector2.down * 7f, TouchPhase.Moved);
                    Drag(Vector2.up * 7f, Vector2.up * 7f, Vector2.up * 7f, TouchPhase.Ended);
                    Drag(Vector2.up * 5f, Vector2.down * 60f, Vector2.up * 5f, TouchPhase.Canceled);
                    Drag(Vector2.down * 5f, Vector2.zero, Vector2.down * 5f, TouchPhase.Stationary);
                    button.OnCancel(trigger);
                    Check(!actions.FireHeld, "Two-thumb cancellation released the trigger");
                }
            }
            finally
            {
                touches[0] = saved;
                count.SetValue(null, oldCount);
                frame.SetValue(null, oldFrame);
                Set(motor, "lookFinger", oldFinger);
                Set(motor, "lastLookPosition", oldPosition);
            }
        }

        private static void VerifyConfirmedDamageNumbers(AarisCombatFeedbackHUD hud,
            GameObject actor, Collider target)
        {
            MethodInfo damage = typeof(AarisEquippedGun).GetMethod("ApplyDamage", Static,
                null, new[] { typeof(Collider), typeof(float), typeof(GameObject), typeof(Vector3?), typeof(float) }, null);
            var deal = (Deal)Delegate.CreateDelegate(typeof(Deal), damage);
            Text[] numbers = (Text[])Read(hud, "numbers");
            int objectsBefore = ((Canvas)Read(hud, "canvas")).GetComponentsInChildren<Transform>(true).Length;
            Vector3 body = target.bounds.center;
            Vector3 head = body + Vector3.up * target.bounds.size.y * .4f;
            Check(deal(target, 10f, actor, body, 1.75f), "Actual body HP loss accepts feedback");
            int bodySlot = ((int)Read(hud, "numberIndex") + numbers.Length - 1) % numbers.Length;
            Text bodyNumber = numbers[bodySlot];
            Check(bodyNumber.gameObject.activeSelf && bodyNumber.text == "10" &&
                bodyNumber.color.r > .9f && bodyNumber.color.g > .9f && bodyNumber.color.b > .7f,
                "Actual body damage projects a crisp light pooled number");
            Check(deal(target, 10f, actor, head, 1.75f), "Actual head HP loss accepts critical feedback");
            int headSlot = ((int)Read(hud, "numberIndex") + numbers.Length - 1) % numbers.Length;
            Text headNumber = numbers[headSlot];
            Check(headNumber.gameObject.activeSelf && headNumber.text == "18" &&
                headNumber.color.r > .95f && headNumber.color.g < .12f && headNumber.color.b < .12f &&
                headNumber.fontSize == bodyNumber.fontSize &&
                headNumber.rectTransform.localScale.x > bodyNumber.rectTransform.localScale.x * 1.3f,
                "Actual headshot number is red and larger without a new font size");
            Type math = typeof(AarisEquippedGun).Assembly.GetType("Aaris.MapReview.AarisCombatFeel", true);
            var scale = (NumberScale)Delegate.CreateDelegate(typeof(NumberScale), math.GetMethod("DamageNumberScale", Static));
            Check(scale(.065f, false) > scale(0f, false) &&
                Mathf.Abs(scale(.3f, false) - 1f) < .001f &&
                Mathf.Abs(scale(.3f, true) - 1.38f) < .001f,
                "Damage pop reaches its peak then settles at stable body and head scales");
            Call(hud, "AnimateNumber", bodySlot, .3f);
            Call(hud, "AnimateNumber", headSlot, .3f);
            Vector2 settled = bodyNumber.rectTransform.anchoredPosition;
            Call(hud, "AnimateNumber", bodySlot, .4f);
            Check(bodyNumber.rectTransform.anchoredPosition.y > settled.y &&
                bodyNumber.rectTransform.localScale.x == scale(.4f, false) &&
                headNumber.rectTransform.localScale.x == scale(.3f, true) &&
                bodyNumber.canvasRenderer.GetAlpha() == 1f,
                "Pooled numbers keep rising at settled scale before fading");
            Call(hud, "AnimateNumber", bodySlot, .62f);
            Check(Mathf.Abs(bodyNumber.canvasRenderer.GetAlpha() - .5f) < .001f,
                "A settled number still fades at half of the fade interval");
            for (int i = 0; i < numbers.Length; i++)
                AarisCombatFeedbackHUD.NotifyOutgoingDamage(actor, 10f, true, body);
            Check(bodyNumber.canvasRenderer.GetAlpha() == 1f &&
                bodyNumber.rectTransform.localScale.x == scale(0f, true),
                "Pool wrap resets faded body digits to a fresh critical hit");
            Call(hud, "AnimateNumber", bodySlot, .62f);
            Check(Mathf.Abs(bodyNumber.canvasRenderer.GetAlpha() - .5f) < .001f &&
                bodyNumber.rectTransform.localScale.x == scale(.62f, true),
                "A reused number reaches the same fade again with its new scale");
            // Measure only event dispatch; canvas rebuild/whole-frame/device
            // allocation evidence is reported separately by the frame soak.
            for (int i = 0; i < 64; i++)
                AarisCombatFeedbackHUD.NotifyOutgoingDamage(actor, i + 1, (i & 1) == 0, body);
            using (var allocation = new AarisCombatSoakAllocationScope())
            {
                allocation.Start();
                for (int i = 0; i < 1000; i++)
                    AarisCombatFeedbackHUD.NotifyOutgoingDamage(actor, i % 200 + 1, (i & 1) == 0, body);
                AarisCombatSoakAllocationScope.Measurement observed = allocation.Stop();
                report.AppendLine("DAMAGE_DISPATCH_GC_ALLOC_EVENTS=" + observed.events);
                report.AppendLine("DAMAGE_DISPATCH_GC_BYTES=" + (allocation.ByteCounterSupported
                    ? observed.bytes.ToString(CultureInfo.InvariantCulture) : "UNAVAILABLE"));
                Check(observed.events == 0 && (!allocation.ByteCounterSupported || observed.bytes == 0),
                    "Calibrated native counter observes no allocations in 1000 warmed damage feedback dispatches");
            }
            Check(((Canvas)Read(hud, "canvas")).GetComponentsInChildren<Transform>(true).Length == objectsBefore &&
                (int)Read(hud, "activeNumberCount") <= numbers.Length,
                "Burst saturation retains the fixed damage-number and canvas object pool");
        }

        private static void Test()
        {
            report = new StringBuilder("Unity " + Application.unityVersion + "\nPLAY_MODE=true\n");
            runtimeError = false; warnings = 0;
            Application.logMessageReceived += Log;
            var root = new GameObject("Temporary combat feel QA");
            int exit = 1, previousFrameRate = Application.targetFrameRate;
            float previousScale = Time.timeScale;
            try
            {
                Time.timeScale = 1f;
                VerifyProductionMath();
                VerifyAcceptedShots(root);
                Check(!runtimeError, "No runtime errors during production combat feel checks");
                exit = 0;
            }
            catch (Exception ex) { report.AppendLine("FAIL " + ex); }
            finally
            {
                root.SetActive(false);
                Time.timeScale = previousScale;
                Application.targetFrameRate = previousFrameRate;
                Application.logMessageReceived -= Log;
                report.AppendLine("WARNINGS=" + warnings);
                report.AppendLine("RESULT=" + (exit == 0 ? "PASS" : "FAIL"));
                try { File.WriteAllText(Path.Combine(Output, "report.txt"), report.ToString()); }
                catch (Exception error)
                {
                    exit = 1;
                    Debug.LogException(error);
                }
                Object.Destroy(root);
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
