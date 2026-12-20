#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview.Editor
{
    // Dedicated batch Editor only. Measure world-space camera motion separately
    // from frame delivery: fixed simulation steps are not a device FPS result.
    public static class AarisForestDropProbe
    {
        const string Key = "Aaris.ForestDropProbe";
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo Yaw = typeof(AarisThirdPersonPlayer).GetField("yaw", Hidden);
        static readonly PropertyInfo HitFrame = typeof(AarisThirdPersonPlayer).GetProperty("TerrainSideHitFrame", Hidden);
        static AarisThirdPersonPlayer motor;
        static AarisOfflineDrop flight;
        static Transform camera;
        static readonly string FireMode = Environment.GetEnvironmentVariable("AARIS_FOREST_FIRE");
        static bool IronSight => FireMode == "iron";
        static bool FireSweep => FireMode == "1" || IronSight;
        static AarisWeaponInventory inventory;
        static Func<float, float> swipeScale;
        static AarisBattleActions fire;
        static float lastShotBeforeSweep;
        static int hz, stage, start, previousFrame, hits, jumps, samples, coveredFrames;
        static Vector3 previous, feet;
        static float worst, worstLanding, worstTurn, lastYaw;
#if AARIS_ASYNC_FLIGHT_QA
        static bool LaunchThroughLoader => Environment.GetEnvironmentVariable("AARIS_FOREST_LAUNCH") == "1";
        static bool maskedOnActivation;

        static void InspectActivation(Scene scene, LoadSceneMode mode)
        {
            if (scene.path != AarisMatchLoading.WorldScenePath) return;
            var player = UnityEngine.Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
            maskedOnActivation = player && player.AimCamera && player.AimCamera.cullingMask == 0 &&
                player.GetComponent<AarisOfflineDrop>() != null;
        }
#endif

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("Run in a dedicated idle batch Editor.");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Unsaved scene");
            string path = AarisMatchLoading.WorldScenePath;
#if AARIS_ASYNC_FLIGHT_QA
            if (LaunchThroughLoader) path = AarisMatchLoading.LaunchScenePath;
#endif
            EditorSceneManager.OpenScene(path);
            SessionState.SetBool(Key, true);
            SessionState.SetFloat(Key + "End", (float)EditorApplication.timeSinceStartup + 180f);
            Attach();
            EditorApplication.isPlaying = true;
        }

        [InitializeOnLoadMethod]
        static void Attach()
        {
            if (!Application.isBatchMode || !SessionState.GetBool(Key, false)) return;
#if AARIS_ASYNC_FLIGHT_QA
            SceneManager.sceneLoaded -= InspectActivation;
            SceneManager.sceneLoaded += InspectActivation;
#endif
            EditorApplication.update -= Step;
            EditorApplication.update += Step;
        }

        static void Write(object target, string name, object value) =>
            target.GetType().GetField(name, Hidden).SetValue(target, value);

        static void Step()
        {
            if (EditorApplication.timeSinceStartup > SessionState.GetFloat(Key + "End", 0f))
            {
                Debug.LogError("Forest drop timeout at stage " + stage);
                EditorApplication.Exit(1);
                return;
            }
            if (!EditorApplication.isPlaying || Time.frameCount < 1 || Time.frameCount == previousFrame) return;
            previousFrame = Time.frameCount;
            try { Advance(); }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        // Reverse a vertical gesture on consecutive frames in settled flight.
        // Compare both the actual arm and optical axis to the commanded view.
        static void CheckPitch(int tick)
        {
            if (tick < 0 || tick > 2) return;
            if (tick > 0)
            {
                float pitch = tick == 1 ? 22f : -18f;
                float radius = flight.IsFreefall ? 9.5f : 8.5f;
                float pivot = flight.IsFreefall ? 3.2f : 4.6f;
                float focusHeight = flight.IsFreefall ? 1.55f : 2.8f;
                Vector3 goal = Quaternion.Euler(-pitch, 90f, 0f) * Vector3.back * radius
                    + Vector3.up * (pivot - focusHeight);
                Vector3 live = camera.position - (motor.transform.position + Vector3.up * focusHeight);
                float armError = Vector3.Angle(goal, live);
                float aimError = Vector3.Angle(-goal, camera.forward);
                Debug.Log($"QA_PITCH hz={hz} canopy={flight.IsUnderCanopy} step={tick} armError={armError:F3} aimError={aimError:F3}");
                if (!(aimError < 1f && armError < 1f && live.sqrMagnitude > 16f))
                    throw new InvalidOperationException("Airborne look lagged a vertical reversal");
            }
            if (tick == 0 && camera.forward.y > -.30f)
                throw new InvalidOperationException("Default descent view lost the island");
            if (tick == 2) return;
            Vector2 gain = AarisThirdPersonPlayer.SwipeDegrees(Vector2.one, Screen.height);
            typeof(AarisOfflineDrop).GetMethod("ApplyLookDrag", Hidden).Invoke(flight,
                new object[] { new Vector2(0f, (tick == 0 ? 40f : -40f) / gain.y) });
        }

        static void Advance()
        {
            if (stage == 0)
            {
#if AARIS_ASYNC_FLIGHT_QA
                if (LaunchThroughLoader && SceneManager.GetActiveScene().path == AarisMatchLoading.LaunchScenePath)
                {
                    AarisLobbyQA.PressStartIfReady();
                    return;
                }
#endif
                motor = UnityEngine.Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
                if (motor == null) return;
                flight = motor.GetComponent<AarisOfflineDrop>();
                if (flight == null) return;
                var screen = (Behaviour)typeof(AarisOfflineDrop).GetField("boarding", Hidden).GetValue(flight);
                if (!(bool)typeof(AarisOfflineDrop).GetField("planeReady", Hidden).GetValue(flight))
                {
                    if (!screen || !screen.isActiveAndEnabled || motor.AimCamera.cullingMask != 0 ||
                        motor.AimCamera.clearFlags != CameraClearFlags.SolidColor)
                        throw new InvalidOperationException("World visible while waiting for aircraft");
                    coveredFrames++;
                    return;
                }
                if (Time.frameCount < 5) return;
                if (screen || motor.AimCamera.cullingMask == 0 ||
                    !(bool)typeof(AarisOfflineDrop).GetProperty("IsRidingAircraft", Hidden).GetValue(flight) ||
                    Vector3.Distance(motor.AimCamera.transform.position, motor.transform.position) > 45f)
                    throw new InvalidOperationException("Camera did not reveal the aircraft");
#if AARIS_ASYNC_FLIGHT_QA
                if (coveredFrames == 0) throw new InvalidOperationException("Async boarding was not exercised");
                if (LaunchThroughLoader && !maskedOnActivation)
                    throw new InvalidOperationException("Island camera exposed at scene activation");
                var rig = motor.GetComponent<AarisCharacterVisual>();
                if (!rig || !rig.HasWorkingHumanoid)
                    throw new InvalidOperationException("Aircraft revealed before the player rig finished loading");
                Debug.Log($"QA_AIRCRAFT loader={LaunchThroughLoader} maskedOnActivation={maskedOnActivation} rigReady=true");
#endif
                Debug.Log($"QA_AIRCRAFT coveredFrames={coveredFrames} restoredMask={motor.AimCamera.cullingMask}");
                camera = motor.AimCamera.transform;
                hz = Environment.GetEnvironmentVariable("AARIS_FOREST_HZ") == "60" ? 60 : 30;
                Time.captureFramerate = hz;
                // Use a fixed line through the island while leaving the
                // airborne controller and native landing surfaces in charge.
                float y = motor.transform.position.y + 6f;
                Write(flight, "pathStart", new Vector3(-920f, y, -170f));
                Write(flight, "pathEnd", new Vector3(920f, y, -170f));
                Write(flight, "planeFlightDirection", Vector3.right);
                Write(flight, "planeHeadingRotation", Quaternion.LookRotation(Vector3.right));
                Write(flight, "flightProgress", .10f);
                Write(flight, "yaw", 90f);
                start = Time.frameCount;
                stage = 1;
                return;
            }
            int elapsed = Time.frameCount - start;
            if (stage == 1)
            {
                // Reverse the flight orbit on consecutive frames. Compare
                // the actual camera to the moving aircraft after each drag.
                if (elapsed == 5 || elapsed == 6)
                {
                    Vector2 gain = AarisThirdPersonPlayer.SwipeDegrees(Vector2.one, Screen.height);
                    typeof(AarisOfflineDrop).GetMethod("ApplyLookDrag", Hidden).Invoke(flight,
                        new object[] { new Vector2((elapsed == 5 ? 180f : -180f) / gain.x, 0f) });
                }
                if (elapsed == 6 || elapsed == 7)
                {
                    Vector3 center = motor.transform.position + Vector3.up * 6f;
                    float along = camera.position.x - center.x;
                    if ((elapsed == 6 ? along : -along) < 22f ||
                        Vector3.Angle(camera.forward, center + Vector3.right * 2.8f + Vector3.up * .8f -
                            camera.position) > .1f)
                        throw new InvalidOperationException("Half-turn crossed the plane or lagged behind the subject");
                    Debug.Log($"QA_AIRCRAFT hz={hz} reversalStep={elapsed - 5} offset={along:F3}");
                }
                if (elapsed < 2 * hz) return;
                flight.OnAction();
                if (!flight.IsFreefall) throw new InvalidOperationException("Eject failed");
                stage = 2;
                return;
            }
            if (stage == 2)
            {
                if (!flight.HasLanded)
                {
                    if (flight.IsUnderCanopy) samples++;
                    CheckPitch(flight.IsFreefall ? elapsed - hz * 4 : samples - hz * 2);
                    previous = camera.position;
                    return;
                }
                if (!motor.enabled || samples < hz) throw new InvalidOperationException("Missing glide or touchdown");
                Debug.Log("QA_ROUTE landed=" + motor.transform.position + " canopySteps=" + samples);
                stage = 3;
                start = Time.frameCount;
                elapsed = 0;
            }
            if (stage == 3)
            {
                worstLanding = Mathf.Max(worstLanding, Vector3.Distance(camera.position, previous));
                previous = camera.position;
                // Keep the no-input baseline. On firing routes also exercise a
                // small look correction on the first grounded frame, before
                // the long canopy arm has settled into the shoulder view.
                if (FireSweep && elapsed == 0)
                {
                    lastYaw = camera.eulerAngles.y;
                    float gain = AarisThirdPersonPlayer.SwipeDegrees(Vector2.right, Screen.height).x;
                    motor.ForwardLookDelta(new Vector2(.25f / gain, 0f));
                }
                if (FireSweep && elapsed == 1)
                {
                    float turned = Mathf.DeltaAngle(lastYaw, camera.eulerAngles.y);
                    Debug.Log($"QA_LANDING_DRAG hz={hz} turn={turned:F4} step={worstLanding:F4}");
                    // The shoulder blend also contributes a small positive yaw.
                    if (!(turned > .20f && turned < .50f))
                        throw new InvalidOperationException("Landing swipe delayed or applied twice");
                }
                if (elapsed < 2 * hz) return;
                // Same native tree as the single-arm clearance fixture. Sweep
                // both ways and repeat after the shoulder timer expires.
                var body = motor.GetComponent<CharacterController>();
                body.enabled = false;
                motor.transform.SetPositionAndRotation(new Vector3(-513.9745f, 15.38f, -136.9503f),
                    Quaternion.Euler(0f, -60f, 0f));
                body.enabled = true;
                motor.ResetCameraAfterVehicle();
                Physics.SyncTransforms();
                if (FireSweep)
                {
                    // Nearby rivals can kill the stationary shooter mid-sweep.
                    // Keep damage live but isolate camera motion from match end.
                    var health = motor.GetComponent<AarisOfflineHealth>();
                    Write(health, "maximumHealth", 1000000f);
                    health.RestoreHealth(health.MaximumHealth);
                    if (IronSight)
                    {
                        inventory = motor.GetComponent<AarisWeaponInventory>();
                        inventory.Current.Configure(AarisWeaponCatalog.Get("Shotgun"), 213u);
                        inventory.ToggleAim();
                        swipeScale = (Func<float, float>)typeof(AarisThirdPersonPlayer)
                            .GetMethod("SwipeLookScale", Hidden).CreateDelegate(typeof(Func<float, float>), motor);
                    }
                }
                start = Time.frameCount;
                stage = 4;
                return;
            }
            if (elapsed <= hz)
            {
                feet = motor.transform.position;
                previous = camera.position - feet;
                lastYaw = camera.eulerAngles.y;
                return;
            }
            float t = (elapsed - hz) / (float)hz;
            Vector3 arm = camera.position - motor.transform.position;
            float step = Vector3.Distance(arm, previous);
            float turn = Mathf.Abs(Mathf.DeltaAngle(camera.eulerAngles.y, lastYaw));
            if (!float.IsFinite(step) || !float.IsFinite(turn) || (motor.transform.position - feet).sqrMagnitude > 1f)
                throw new InvalidOperationException("Invalid pose during the stationary sweep");
            if ((int)HitFrame.GetValue(motor) == Time.frameCount) hits++;
            if (step > 21f / hz + .01f) jumps++;
            if (step > worst) worst = step;
            worstTurn = Mathf.Max(worstTurn, turn);
            previous = arm;
            lastYaw = camera.eulerAngles.y;
            float target = -60f + Mathf.PingPong(t * 120f, 120f);
            if (FireSweep)
            {
                // Start after the one-second settle, then keep a single press.
                // Use the same pixel input as a HUD drag, including orbit carry.
                if (fire == null)
                {
                    fire = motor.GetComponent<AarisBattleActions>();
                    if (!fire || !fire.IsArmed) throw new InvalidOperationException("Missing sweep weapon");
                    lastShotBeforeSweep = fire.LastShootTime;
                    fire.SetFireHeld(true);
                }
                if (!fire.FireHeld) throw new InvalidOperationException("Fire missing during tree sweep");
                float delta = Mathf.DeltaAngle((float)Yaw.GetValue(motor), target);
                float gain = AarisThirdPersonPlayer.SwipeDegrees(Vector2.right, Screen.height).x;
                if (IronSight)
                {
                    if (!inventory.Aiming || inventory.Current.Spec.scopePower != 0)
                        throw new InvalidOperationException("Iron sight lost during tree sweep");
                    gain *= swipeScale(Mathf.Clamp(Time.deltaTime, 0f, .15f));
                }
                motor.ForwardLookDelta(new Vector2(delta / gain, 0f));
                if (Mathf.Abs(Mathf.DeltaAngle((float)Yaw.GetValue(motor), target)) > .01f)
                    throw new InvalidOperationException("Fire drag did not reach the requested yaw");
            }
            else Yaw.SetValue(motor, target);
            if (t < 8f) return;
            if (FireSweep)
            {
                fire.SetFireHeld(false);
                if (fire.FireHeld || fire.LastShootTime <= lastShotBeforeSweep)
                    throw new InvalidOperationException("Tree sweep must fire and release");
                Debug.Log($"QA_FOREST_FIRE hz={hz} shot=true released=true");
            }
            if (hits == 0) throw new InvalidOperationException("Route missed the terrain-side obstacle");
            Debug.Log($"QA_ROUTE hz={hz} touches={hits} jumps={jumps} maxTreeStep={worst:F4} maxYawStep={worstTurn:F3} maxLandingStep={worstLanding:F4}");
            // The controlled line lands without movement input. Respect the
            // controller's 21 m/s handoff bound, allowing for float rounding.
            if (jumps != 0 || !float.IsFinite(worstLanding) || worstLanding > 21f / hz + .01f ||
                worstTurn < 60f / hz || worstTurn > 240f / hz)
                throw new InvalidOperationException("Camera discontinuity or stalled turn on the fixed route");
            SessionState.SetBool(Key, false);
            EditorApplication.update -= Step;
            EditorApplication.Exit(0);
        }
    }
}
#endif
