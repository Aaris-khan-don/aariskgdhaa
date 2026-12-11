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
        private delegate float Gap(float baseline, float stance, float speed, float ceiling, bool air, float bloom);
        private delegate bool Deal(Collider collider, float amount, GameObject attacker, Vector3? point, float multiplier);
        private delegate float NumberScale(float age, bool headshot);

        static AarisCombatFeelQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            Directory.CreateDirectory(Output);
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Tested", false);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Exit", 1);
        }

        private static void Tick()
        {
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session, false);
                EditorApplication.Exit(SessionState.GetInt(Session + "Exit", 1));
                return;
            }
            if (SessionState.GetBool(Session + "Start", false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Start", false);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SessionState.SetBool(Session, true);
                EditorApplication.isPlaying = true;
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
            float standing = gap(21f, 1f, 0f, 4.2f, false, 0f);
            float crouching = gap(21f, .78f, 0f, 4.2f, false, 0f);
            float prone = gap(21f, .55f, 0f, 4.2f, false, 0f);
            Check(prone < crouching && crouching < standing &&
                gap(21f, 1f, 4.2f, 4.2f, false, 0f) > standing &&
                gap(21f, 1f, 0f, 4.2f, true, 0f) > standing &&
                gap(21f, 1f, 0f, 4.2f, false, 5f) > standing,
                "Crosshair reflects stance, actual movement, air and accepted-shot bloom");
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
            VerifyConfirmedDamageNumbers(hud, actor, box);
            uint seedAfter = (uint)Read(gun, "spreadSeed");
            Check(seedAfter != seedBefore && !gun.TryFire(camera, actor) &&
                (uint)Read(gun, "spreadSeed") == seedAfter &&
                (float)Read(inventory, "visualRecoilDegrees") == kick &&
                (float)Read(hud, "shotBloom") == bloom,
                "Rejected cooldown shot changes neither RNG nor feedback");
            Set(gun, "nextFire", Time.time - .01f);
            Check(gun.TryFire(camera, actor) && Time.time == shotTime &&
                gun.Magazine == ammo - 2 && (int)Read(gun, "recoilShotIndex") == 2 &&
                (float)Read(inventory, "visualRecoilDegrees") > kick &&
                (float)Read(hud, "shotBloom") > bloom &&
                (float)Read(motor, "recoilPitchOffset") > cameraKick,
                "Two accepted same-frame rounds produce two distinct feedback impulses");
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
            Check(inventory.Aiming && Mathf.Abs(magnification - 6f) < .0001f &&
                label.text == "6X ADS" && ring.gameObject.activeSelf &&
                strokes[0].rectTransform.sizeDelta.y <= 1.5f &&
                (camera.cullingMask & (1 << 8)) == 0 &&
                Camera.allCamerasCount == cameras && camera.targetTexture == null,
                "Six-power ADS uses the sole camera, thin reticle and clear local-player layer");
            inventory.ToggleAim();
            Check(camera.cullingMask == originalMask && !inventory.Aiming &&
                (float)Read(motor, "sniperBreathBlend") == 0f,
                "Scope exit restores the player bit while preserving unrelated mask changes");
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
            motor.ApplyWeaponRecoil(2f, .2f);
            motor.enabled = false;
            Call(inventory, "Update");
            Check((float)Read(motor, "recoilPitchOffset") == 0f &&
                (float)Read(motor, "recoilPitchVelocity") == 0f &&
                (float)Read(inventory, "visualRecoilDegrees") == 0f &&
                camera.cullingMask == originalMask,
                "Suspended or defeated motor relinquishes recoil and optical visibility");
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
                File.WriteAllText(Path.Combine(Output, "report.txt"), report.ToString());
                Object.Destroy(root);
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
