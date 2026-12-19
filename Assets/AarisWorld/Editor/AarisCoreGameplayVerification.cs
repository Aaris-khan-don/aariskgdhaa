using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    [InitializeOnLoad]
    public static class AarisCoreGameplayVerification
    {
        static readonly string Root = Path.Combine(Path.GetTempPath(), "aaris-core-gameplay-verification");
        const string Scene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        const string Session = "AarisCoreGameplayVerificationActiveV1";
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static int stage;
        static AarisThirdPersonPlayer player;
        static AarisBattleActions battle;
        static Animator rig;
        static AarisOfflineGlooWall wall;
        static int walls;
        static AarisCoreGameplayVerification()
        {
            EditorApplication.update += Tick;
            Application.logMessageReceived += LogRuntimeError;
        }

        // Run with -batchmode -executeMethod Aaris.MapReview.Editor.AarisCoreGameplayVerification.Run.
        // Omit -quit: this verifier exits after leaving Play Mode.
        public static void Run()
        {
            Directory.CreateDirectory(Root);
            SessionState.SetBool(Session, false);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Errors", 0);
            SessionState.SetFloat(Session + "Deadline", (float)EditorApplication.timeSinceStartup + 240f);
            SessionState.SetBool(Session + "Start", true);
        }

        static void Finish(bool failed)
        {
            if (failed) SessionState.SetInt(Session + "Errors", SessionState.GetInt(Session + "Errors", 0) + 1);
            SessionState.SetBool(Session, false);
            SessionState.SetBool(Session + "Finish", true);
            if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
        }

        static void Note(string message) => File.AppendAllText(Root + "/result.txt", message + "\n");
        static void Check(bool result, string name)
        {
            Note((result ? "PASS " : "FAIL ") + name);
            if (!result) throw new InvalidOperationException(name);
        }

        static void LogRuntimeError(string condition, string stack, LogType type)
        {
            if (!SessionState.GetBool(Session, false) ||
                (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)) return;
            // Fresh headless projects can race Unity's editor-only Quick Search
            // indexer during the first Play Mode reload. That exception never
            // originates from game assemblies and must not masquerade as a
            // runtime gameplay failure. Keep every other error/exception fatal.
            if (!string.IsNullOrEmpty(stack) &&
                (stack.IndexOf("UnityEditor.Search.SearchDatabase", StringComparison.Ordinal) >= 0 ||
                 stack.IndexOf("UnityEditor.Search.SearchInit", StringComparison.Ordinal) >= 0))
            {
                Note("IGNORED_EDITOR_INFRASTRUCTURE UnityEditor.Search");
                return;
            }
            SessionState.SetInt(Session + "Errors", SessionState.GetInt(Session + "Errors", 0) + 1);
            Note("RUNTIME_ERROR " + condition.Split('\n')[0]);
        }

        static float HeadHeight() => rig.GetBoneTransform(HumanBodyBones.Head).position.y - player.transform.position.y;

        static void VerifyCameraClearsTheRenderedPath()
        {
            var cameraTransform = player.AimCamera.transform;
            var capsule = player.GetComponent<CharacterController>();
            var motor = typeof(AarisThirdPersonPlayer);
            var place = motor.GetMethod("PlaceCamera", Private);
            var spring = motor.GetField("cameraVelocity", Private);
            var landingHandoff = motor.GetField("aerialCameraHandoffUntil", Private);
            Vector3 savedPlayerPosition = player.transform.position;
            Vector3 savedCameraPosition = cameraTransform.position;
            Quaternion savedCameraRotation = cameraTransform.rotation;
            var savedSpring = (Vector3)spring.GetValue(player);
            float savedLandingHandoff = (float)landingHandoff.GetValue(player);
            var wall = new GameObject("Temporary camera clearance wall");
            wall.SetActive(false);
            wall.AddComponent<BoxCollider>().size = new Vector3(.5f, 4f, .08f);
            try
            {
                capsule.enabled = false;
                player.transform.position = new Vector3(1250f, 150f, 1250f);
                // Finish the earlier landing fixture before measuring the normal follow spring.
                landingHandoff.SetValue(player, -10f);
                place.Invoke(player, new object[] { true });
                Vector3 pivot = player.transform.position + Vector3.up * battle.CameraEyeHeight;
                Vector3 wanted = cameraTransform.position;
                VerifySwipeOrbit(pivot, wanted);
                Vector3 previous = wanted + cameraTransform.right * 7f;
                Vector3 velocity = Vector3.zero;
                Vector3 unconstrained = Vector3.SmoothDamp(previous, wanted, ref velocity,
                    .07f, Mathf.Infinity, Mathf.Clamp(Time.deltaTime, 0f, .15f));
                Vector3 arc = unconstrained - pivot;
                wall.transform.SetPositionAndRotation(pivot + arc * .5f,
                    Quaternion.LookRotation(arc));
                wall.SetActive(true);
                Physics.SyncTransforms();
                Vector3 target = wanted - pivot;
                Check(!Physics.SphereCast(pivot, .18f, target.normalized, out _,
                    target.magnitude, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore),
                    "Desired camera orbit is clear");
                Check(Physics.SphereCast(pivot, .18f, arc.normalized, out RaycastHit contact,
                    arc.magnitude, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    contact.collider.gameObject == wall,
                    "A wall blocks the intermediate camera position during a turn");
                cameraTransform.position = previous;
                spring.SetValue(player, Vector3.zero);
                place.Invoke(player, new object[] { false });
                Vector3 safe = pivot + arc.normalized * Mathf.Max(0f, contact.distance - .08f);
                Check(Vector3.Distance(cameraTransform.position, safe) < .02f &&
                    (Vector3)spring.GetValue(player) == Vector3.zero,
                    "Camera sweep clamps the rendered turn and stops the spring");

                wall.transform.SetPositionAndRotation(pivot + target * .5f,
                    Quaternion.LookRotation(target));
                Physics.SyncTransforms();
                place.Invoke(player, new object[] { true });
                Check(Vector3.Distance(cameraTransform.position, pivot) < target.magnitude * .5f,
                    "Instant camera handoff stops before the wall");
                VerifyTreeClearance(wall);
            }
            finally
            {
                wall.SetActive(false);
                Object.Destroy(wall);
                player.transform.position = savedPlayerPosition;
                capsule.enabled = true;
                cameraTransform.SetPositionAndRotation(savedCameraPosition, savedCameraRotation);
                spring.SetValue(player, savedSpring);
                landingHandoff.SetValue(player, savedLandingHandoff);
            }
        }

        static void VerifySwipeOrbit(Vector3 pivot, Vector3 start)
        {
            var motor = typeof(AarisThirdPersonPlayer);
            var yaw = motor.GetField("yaw", Private);
            var look = motor.GetMethod("Look", Private);
            var place = motor.GetMethod("PlaceCamera", Private);
            var spring = motor.GetField("cameraVelocity", Private);
            float original = (float)yaw.GetValue(player);
            Vector3 saved = (Vector3)spring.GetValue(player);
            try
            {
                // Use the same sensitivity and resolution scaling as a real drag.
                look.Invoke(player, new object[] { new Vector2(100f, 0f) });
                float step = (float)yaw.GetValue(player) - original;
                Check(step > .1f, "Horizontal swipe reaches the motor");
                look.Invoke(player, new object[] { new Vector2(100f * (180f / step - 1f), 0f) });
                spring.SetValue(player, Vector3.zero);
                Vector3 expected = pivot + Quaternion.Euler(0f, 180f, 0f) * (start - pivot);
                for (int pass = 0; pass < 2; pass++)
                {
                    place.Invoke(player, new object[] { false });
                    Check(Vector3.Distance(player.AimCamera.transform.position, expected) < .02f,
                        pass == 0 ? "Half-turn preserves shoulder radius" : "Swipe consumed exactly once");
                }
            }
            finally
            {
                yaw.SetValue(player, original);
                spring.SetValue(player, saved);
                place.Invoke(player, new object[] { true });
            }
        }

        // Replay the island walk where a 7 cm player step moved the camera
        // over three metres. Keep the real terrain and use a temporary wall
        // to test the case where the alternate path is also obstructed.
        static void VerifyTreeClearance(GameObject blocker)
        {
            var motor = typeof(AarisThirdPersonPlayer);
            var step = motor.GetField("inwardCameraStep", Private);
            var retreat = motor.GetField("treeStep", Private);
            var previousArm = motor.GetField("priorViewArm", Private);
            var recovery = motor.GetField("treeRecoveryUntil", Private);
            object savedRetreat = retreat.GetValue(player);
            object savedArm = previousArm.GetValue(player);
            object savedRecovery = recovery.GetValue(player);
            var until = motor.GetField("centeredUntil", Private);
            var spring = motor.GetField("cameraVelocity", Private);
            var clearance = (Func<Vector3, Vector3, Vector3, float, Vector3>)motor.GetMethod("CameraClearanceStep", Private)
                .CreateDelegate(typeof(Func<Vector3, Vector3, Vector3, float, Vector3>), player);
            var resolve = (Func<Vector3, Vector3, Vector3>)motor.GetMethod("ObstructionSafe", Private)
                .CreateDelegate(typeof(Func<Vector3, Vector3, Vector3>), player);
            var keepCentered = (Func<Vector3, Vector3, float, bool>)motor.GetMethod("KeepCameraCentered", Private)
                .CreateDelegate(typeof(Func<Vector3, Vector3, float, bool>), player);
            Vector3 savedStep = (Vector3)step.GetValue(player);
            Vector3 savedSpring = (Vector3)spring.GetValue(player);
            float savedUntil = (float)until.GetValue(player);
            try
            {
                Vector3 pivot = new Vector3(-513.9745f, 16.7687f, -136.9503f);
                Quaternion orbit = Quaternion.Euler(12f, -.5f, 0f);
                Vector3 arm = orbit * new Vector3(.55f, 0f, -4.2f);
                Vector3 inward = orbit * Vector3.left * .20f;
                Vector3 target = pivot + arm;
                Check(Physics.SphereCast(pivot, .18f, arm.normalized, out RaycastHit tree,
                    arm.magnitude + .08f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    tree.collider is TerrainCollider && tree.distance < 1.5f,
                    "Walking pose still grazes a terrain tree near the shoulder");
                Vector3 axis = orbit * Vector3.right;
                spring.SetValue(player, Vector3.zero);
                Check(clearance(Vector3.zero, arm, axis, 1f / 60f) == Vector3.zero,
                    "An idle camera cannot start a shoulder correction");
                spring.SetValue(player, Vector3.up);
                step.SetValue(player, clearance(Vector3.zero, arm, axis, 1f / 60f));
                Vector3 blocked = resolve(pivot, target);
                Check(Vector3.Distance(pivot, blocked) <= tree.distance - .079f,
                    "Vertical camera motion alone retains the original wall padding");
                spring.SetValue(player, axis);
                Vector3 turnStep = clearance(Vector3.zero, arm, axis, 1f / 60f);
                Check(Vector3.Distance(turnStep, inward) < .001f,
                    "Turning in place gets a bounded inward step without joystick movement");
                step.SetValue(player, turnStep);
                Vector3 shifted = resolve(pivot, target);
                Check(Vector3.Distance(shifted, target + inward) < .002f &&
                    !Physics.SphereCast(pivot, .18f, (shifted - pivot).normalized, out _,
                        Vector3.Distance(pivot, shifted) + .08f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore), "The inward step retains an unobstructed camera arm");
                // Release the stick at the tree. The old timer let the
                // spring snap forward more than three metres while idle.
                step.SetValue(player, Vector3.zero);
                float retry = (float)until.GetValue(player);
                Check(keepCentered(pivot, target, retry) &&
                    (float)until.GetValue(player) > retry,
                    "Stopping beside a trunk postpones the blocked shoulder return");
                float nextRetry = (float)until.GetValue(player);
                Check(keepCentered(pivot, shifted, retry + .1f) &&
                    (float)until.GetValue(player) == nextRetry,
                    "A held camera waits for the next shoulder check");
                Check(!keepCentered(pivot, shifted, nextRetry) &&
                    (float)until.GetValue(player) == 0f && !keepCentered(pivot, target, nextRetry + 1f),
                    "A clear return releases centering until a new graze");
                // Returning to the shoulder at 90 steps/s exposed a second
                // graze. Replay its 86 cm loss, including the 8 cm wall gap.
                Vector3 returning = pivot + arm.normalized * (tree.distance + .78f);
                Vector3 shortStep = orbit * Vector3.left * (12f / 90f);
                step.SetValue(player, shortStep);
                Check(Vector3.Distance(resolve(pivot, returning), returning + shortStep) < .002f,
                    "A sub-metre graze during shoulder recovery still takes a clear inward step");
                step.SetValue(player, Vector3.zero);
                previousArm.SetValue(player, shifted - pivot);
                retreat.SetValue(player, 14f / 60f);
                Vector3 pulled = resolve(pivot, target);
                Check(Vector3.Distance(pulled, Vector3.MoveTowards(shifted, pivot, 14f / 60f)) < .002f &&
                    !Physics.SphereCast(pivot, .18f, (pulled - pivot).normalized, out _,
                        Vector3.Distance(pivot, pulled) + .08f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore), "Turning into a tree retracts along the clear previous arm");
                step.SetValue(player, inward);
                blocker.transform.SetPositionAndRotation(pivot + (shifted - pivot) * .75f,
                    Quaternion.LookRotation(arm));
                Physics.SyncTransforms();
                Check(Vector3.Distance(resolve(pivot, target), blocked) < .002f,
                    "A blocked alternate cannot put the camera behind a second obstacle");
            }
            finally
            {
                step.SetValue(player, savedStep);
                retreat.SetValue(player, savedRetreat);
                previousArm.SetValue(player, savedArm);
                recovery.SetValue(player, savedRecovery);
                spring.SetValue(player, savedSpring);
                until.SetValue(player, savedUntil);
            }
        }

        static void VerifyStarterLootSelection()
        {
            var inventory = player.GetComponent<AarisWeaponInventory>();
            Check(inventory != null && !inventory.HasAnyGun, "Pickup test starts unarmed");
            var previousWorld = (AarisWeaponLootWorld)typeof(AarisWeaponInventory)
                .GetField("lootWorld", Private).GetValue(inventory);
            var fixture = new GameObject("Temporary pickup selection check");
            try
            {
                var world = fixture.AddComponent<AarisWeaponLootWorld>();
                var worldType = typeof(AarisWeaponLootWorld);
                worldType.GetField("inventory", Private).SetValue(world, inventory);
                worldType.GetField("player", Private).SetValue(world, player.transform);
                inventory.BindLootWorld(world);
                worldType.GetField("consumed", Private).SetValue(world, new bool[5]);
                var candidateVisuals = new AarisWeaponPickup[5];
                worldType.GetField("candidateVisuals", Private).SetValue(world, candidateVisuals);
                var active = (List<AarisWeaponPickup>)worldType.GetField("active", Private).GetValue(world);
                var drop = new AarisWeaponState(AarisWeaponCatalog.Get("SMG"), 1u);
                var authored = new AarisWeaponState(AarisWeaponCatalog.Get("AssaultRifle"), 2u);
                Vector3 origin = player.transform.position;
                Vector3 direction = Vector3.zero;
                var canReach = worldType.GetMethod("CanReachPoint", Private);
                bool Reach(Vector3 point) => (bool)canReach.Invoke(world, new object[] { point });
                for (int i = 0; i < 8; i++)
                {
                    Vector3 candidate = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward;
                    if (!Reach(origin + candidate) || !Reach(origin + candidate * 1.8f)) continue;
                    direction = candidate;
                    break;
                }
                Check(direction != Vector3.zero, "Two ground weapons can be reached from the test position");
                var nearerDrop = worldType.GetMethod("CreateDropped", Private).Invoke(world,
                    new object[] { drop, origin + direction, Quaternion.identity, true, false });
                Check(nearerDrop != null && active.Count == 1, "Real dropped weapon is within reach");
                var droppedPickup = active[0];
                AarisWeaponPickup AddAuthoredPickup(int index, AarisWeaponState state = null)
                {
                    var item = new GameObject("Authored loot check");
                    item.transform.SetParent(fixture.transform, false);
                    item.transform.position = origin + direction * 1.8f;
                    var pickup = item.AddComponent<AarisWeaponPickup>();
                    Check(pickup.Initialize(state ?? authored, index), "Authored floor weapon model loads");
                    active.Add(pickup);
                    candidateVisuals[index] = pickup;
                    return pickup;
                }
                bool Refresh() => (bool)worldType.GetMethod("RefreshPickups", Private)
                    .Invoke(world, new object[] { origin, Time.unscaledTime, false });

                var automatic = AddAuthoredPickup(0);
                var floorMesh = (Transform)ReadPrivate(automatic, "model");
                var floorParts = floorMesh.GetComponentsInChildren<Renderer>(true);
                var floorFinish = floorParts.Select(part => part.sharedMaterial).ToArray();
                var droppedMesh = (Transform)ReadPrivate(droppedPickup, "model");
                Physics.SyncTransforms();
                Check(Refresh() && automatic.IsConsumed && !droppedPickup.IsConsumed,
                    "Initial auto-pickup selects reachable authored loot past a nearer manual drop");
                Check(floorMesh && floorMesh == inventory.Current.transform.GetChild(0) &&
                    ReadPrivate(automatic, "model") == null &&
                    floorParts.All(r => r.gameObject.layer == player.gameObject.layer) &&
                    floorFinish.SequenceEqual(floorParts.Select(r => r.sharedMaterial)) &&
                    (int)ReadPrivate(world, "playerPickupFrame") == Time.frameCount &&
                    SameWeaponState(authored, inventory.Current.CaptureState()),
                    "Automatic pickup hands the actual floor mesh and finish to the player once");
                Check(candidateVisuals[0] == null, "Picking a floor weapon releases its indexed visual");
                CallPrivate(inventory, "PrepareGroundEffects");
                Check(ReadPrivate(inventory, "preparedEffects") == null,
                    "A first pickup cannot synchronously trigger speculative preparation of another weapon");
                for (int step = 0; step < 3; step++)
                {
                    typeof(AarisWeaponInventory).GetField("nextEffectsStep", Private).SetValue(inventory, 0f);
                    CallPrivate(inventory, "PrepareGroundEffects");
                    Check((int)ReadPrivate(inventory, "preparedSteps") == step + 1,
                        "Quiet ground frames integrate only one effects group at a time");
                }
                var ready = (AarisEquippedGun)ReadPrivate(inventory, "preparedEffects");
                Check(!ready.Configured && !ready.gameObject.activeSelf && ready.transform.parent == world.transform &&
                    ready.GetComponentsInChildren<Renderer>(true).Length == 14 && !inventory.HasStowedGun,
                    "Ground preparation leaves an inert set of effects with no weapon or extra slot");
                var otherAuthored = AddAuthoredPickup(1);
                world.RequestPickup();
                Check(Refresh() && droppedPickup.IsConsumed && !otherAuthored.IsConsumed && inventory.HasStowedGun,
                    "Explicit PICK takes the nearer dropped weapon and stows the first gun");
                Check(droppedMesh && inventory.Current == ready && droppedMesh == inventory.Current.transform.GetChild(0) &&
                    floorMesh == ((AarisEquippedGun)ReadPrivate(inventory, "stowed")).transform.GetChild(0) &&
                    SameWeaponState(drop, inventory.Current.CaptureState()),
                    "Manual pickup transfers the dropped model and keeps the previous model on the back");
                VerifyMatchingEquippedReuse(inventory, world, fixture.transform,
                    origin + direction * 1.8f, AddAuthoredPickup);
                VerifyDifferentModelExchange(inventory, world, AddAuthoredPickup);
                VerifyConsumedPickupRebind(fixture.transform, drop.Spec, authored.Spec);
            }
            finally
            {
                inventory.TryRemove(out _);
                inventory.TryRemove(out _);
                inventory.BindLootWorld(previousWorld);
                fixture.SetActive(false);
                Object.Destroy(fixture);
            }
        }

        static void VerifyPreparedEffects()
        {
            var inventory = player.GetComponent<AarisWeaponInventory>();
            var pending = typeof(AarisWeaponInventory).GetField("preparedEffects", Private);
            Check(!inventory.HasAnyGun && pending.GetValue(inventory) == null,
                "First floor pickup leaves no pending weapon effects");
            foreach (int count in new[] { 1, 2, 3 })
            {
                var root = new GameObject("Temporary flight effects");
                root.SetActive(false);
                var gun = root.AddComponent<AarisEquippedGun>();
                try
                {
                    for (int i = 0; i < count; i++) CallPrivate(gun, "PrepareEffects", i);
                    var effects = root.GetComponentsInChildren<Renderer>(true);
                    Check(!gun.Configured && !gun.isActiveAndEnabled &&
                        effects.Length == (count == 1 ? 1 : count == 2 ? 11 : 14) &&
                        effects.All(r => !r.enabled), $"Flight step {count} is inert");
                    pending.SetValue(inventory, gun);
                    Check(!inventory.TryPickup(null, out _) && ReferenceEquals(pending.GetValue(inventory), gun),
                        $"Invalid pickup preserves flight step {count}");
                    bool shotgun = count != 1;
                    var spec = AarisWeaponCatalog.Get(shotgun ? "Shotgun" : "SMG");
                    var state = new AarisWeaponState(spec, 321u);
                    Check(inventory.TryPickup(state, out var old) && old == null &&
                        inventory.Current == gun && gun.isActiveAndEnabled &&
                        !inventory.HasStowedGun && pending.GetValue(inventory) == null &&
                        SameWeaponState(state, gun.CaptureState()),
                        $"Flight step {count} binds exactly one complete weapon");
                    var muzzle = (Transform)ReadPrivate(gun, "muzzleFlashTransform");
                    var casing = (Renderer)ReadPrivate(gun, "casingRenderer");
                    var shells = (Array)ReadPrivate(gun, "shellTrail");
                    var model = root.transform.GetChild(0).GetComponentInChildren<Renderer>(true);
                    Check(model != null && !effects.Contains(model) &&
                        effects.All(r => r != null && r.transform.IsChildOf(root.transform)) &&
                        Mathf.Abs(muzzle.localPosition.z - spec.presentationLengthMetres * .62f) < .00001f &&
                        root.GetComponentsInChildren<LineRenderer>(true).Length == 3 &&
                        Mathf.Abs(casing.transform.localScale.y - (shotgun ? .024f : .015f)) < .00001f &&
                        casing.sharedMaterial.name == (shotgun ? "Aaris Shared Shotgun Shell" : "Aaris Shared Brass Casing") &&
                        shells.Length == 9 && shells.Cast<object>().All(s =>
                        {
                            var r = (Renderer)ReadPrivate(s, "renderer");
                            return r.sharedMaterial == casing.sharedMaterial &&
                                r.transform.localScale == casing.transform.localScale;
                        }), $"Flight step {count} keeps the model, muzzle, tracers and all ten casings aligned");
                    Check(inventory.TryRemove(out var removed) && SameWeaponState(state, removed),
                        $"Flight step {count} round-trips ammunition and shot state");
                }
                finally
                {
                    if (ReferenceEquals(pending.GetValue(inventory), gun)) pending.SetValue(inventory, null);
                    if (inventory.Current == gun) inventory.TryRemove(out _);
                    if (root != null) Object.Destroy(root);
                }
            }
        }

        static object ReadPrivate(object target, string field) =>
            target.GetType().GetField(field, Private).GetValue(target);

        static object CallPrivate(object target, string method, params object[] arguments) =>
            target.GetType().GetMethod(method, Private).Invoke(target, arguments);

        static bool SameWeaponState(AarisWeaponState left, AarisWeaponState right) =>
            left != null && right != null && ReferenceEquals(left.Spec, right.Spec) &&
            left.Magazine == right.Magazine && left.Reserve == right.Reserve &&
            left.ReloadUntil == right.ReloadUntil && left.NextShotAt == right.NextShotAt &&
            left.Reloading == right.Reloading && left.SpreadSeed == right.SpreadSeed;

        static AarisWeaponState DroppedState(object record) =>
            (AarisWeaponState)record.GetType().GetField("state").GetValue(record);

        static void VerifyMatchingEquippedReuse(AarisWeaponInventory inventory,
            AarisWeaponLootWorld world, Transform fixture, Vector3 point,
            Func<int, AarisWeaponState, AarisWeaponPickup> addPickup)
        {
            AarisEquippedGun held = inventory.Current;
            var spare = (AarisEquippedGun)ReadPrivate(inventory, "stowed");
            Check(held != null && spare != null && held.Spec != spare.Spec,
                "Same-model exchange starts with two independent physical slots");
            Transform heldRoot = held.transform;
            int slot = (int)ReadPrivate(inventory, "equippedSlot");
            AarisWeaponState spareState = spare.CaptureState();
            var outgoing = new AarisWeaponState(held.Spec, 4, 37,
                Time.time + 9f, Time.time + .7f, true, 0x12345u);
            held.Configure(outgoing);
            inventory.ToggleAim();
            Check(inventory.Aiming, "Same-model exchange begins while ADS is active");
            typeof(AarisBattleActions).GetField("fireHeld", Private).SetValue(battle, true);
            typeof(AarisBattleActions).GetField("semiShotQueued", Private).SetValue(battle, true);
            typeof(AarisBattleActions).GetField("punchContactTime", Private).SetValue(battle, Time.time + 1f);
            CallPrivate(held, "TriggerMuzzleFlash");
            for (int i = 0; i < 3; i++)
                CallPrivate(held, "TriggerTracer", player.transform.position + Vector3.up,
                    player.transform.position + Vector3.up + Vector3.forward * 10f);
            CallPrivate(held, "EjectCasingNow");
            CallPrivate(held, "EjectCasingNow");
            CallPrivate(held, "ScheduleCasingEjection");
            var flash = (Renderer)ReadPrivate(held, "muzzleFlashRenderer");
            var casing = (Renderer)ReadPrivate(held, "casingRenderer");
            var extraCasing = (Renderer)ReadPrivate(((Array)ReadPrivate(held, "shellTrail")).GetValue(0), "renderer");
            var tracer = (LineRenderer)ReadPrivate(held, "tracerRenderer");
            LineRenderer[] tracers = held.GetComponentsInChildren<LineRenderer>(true);
            Check(flash != null && flash.enabled && casing != null && casing.enabled &&
                extraCasing != null && extraCasing.enabled && tracer != null && tracer.enabled &&
                tracers.Length == 3 && tracers.All(item => item.enabled) &&
                (int)ReadPrivate(held, "pendingCasingEjections") > 0,
                "Same-model exchange has real active native effects and an old pending casing");
            Renderer[] beforeRenderers = held.GetComponentsInChildren<Renderer>(true);
            int[] beforeRendererIds = beforeRenderers.Select(item => item.GetInstanceID()).ToArray();
            var incoming = new AarisWeaponState(held.Spec, 7, 19,
                Time.time + 3f, Time.time + .4f, true, 0x78654u);
            AarisWeaponPickup pickup = addPickup(2, incoming);
            var records = (System.Collections.IList)ReadPrivate(world, "dropped");
            int beforeDrops = records.Count;
            CallPrivate(world, "TakeDisplayedPickup", pickup, 2);
            Check(pickup.IsConsumed && ((bool[])ReadPrivate(world, "consumed"))[2] &&
                ((AarisWeaponPickup[])ReadPrivate(world, "candidateVisuals"))[2] == null,
                "Real full-slot floor transaction consumes exactly the displayed record");
            Check(inventory.Current == held && held.transform == heldRoot &&
                (int)ReadPrivate(inventory, "equippedSlot") == slot &&
                (AarisEquippedGun)ReadPrivate(inventory, "stowed") == spare,
                "Identical full-slot replacement keeps both native weapon identities and slot indices");
            Check(held.GetComponentsInChildren<Renderer>(true).Select(item => item.GetInstanceID())
                    .SequenceEqual(beforeRendererIds) &&
                (Renderer)ReadPrivate(held, "casingRenderer") == casing,
                "Identical exchange creates no replacement FBX, muzzle, casing or tracer renderers");
            Check(SameWeaponState(held.CaptureState(), incoming) && SameWeaponState(spare.CaptureState(), spareState),
                "Incoming magazine, reserve, reload, shot deadline and RNG replace only the hand state");
            Check(records.Count == beforeDrops + 1 && SameWeaponState(DroppedState(records[records.Count - 1]), outgoing),
                "Real floor replacement preserves the complete outgoing reload and ammunition record");
            Check(!flash.enabled && !casing.enabled && !extraCasing.enabled &&
                tracers.All(item => !item.enabled) &&
                (int)ReadPrivate(held, "pendingCasingEjections") == 0 &&
                !inventory.Aiming && !battle.FireHeld &&
                !(bool)ReadPrivate(battle, "semiShotQueued") &&
                (float)ReadPrivate(battle, "punchContactTime") < 0f &&
                (AarisEquippedGun)ReadPrivate(battle, "equippedGun") == held,
                "Reused gun clears old native effects, ADS, queued trigger and melee contact");
            CallPrivate(world, "TakeDisplayedPickup", pickup, 2);
            Check(records.Count == beforeDrops + 1 && SameWeaponState(held.CaptureState(), incoming),
                "A repeated tap cannot consume the old floor gun or duplicate its outgoing drop");
            Check(!inventory.TryPickup(null, out AarisWeaponState invalidDrop) && invalidDrop == null &&
                inventory.Current == held && SameWeaponState(held.CaptureState(), incoming),
                "Invalid replacement leaves the physical gun and its accepted ammunition untouched");
            var copiedSpec = (AarisWeaponSpec)typeof(object).GetMethod("MemberwiseClone", Private)
                .Invoke(incoming.Spec, null);
            object[] differentIdentity = { new AarisWeaponState(copiedSpec, 55u), null };
            Check(!(bool)CallPrivate(held, "TryReplaceMatchingState", differentIdentity) &&
                differentIdentity[1] == null && SameWeaponState(held.CaptureState(), incoming),
                "Matching IDs on different specs cannot silently reuse incompatible visual configuration");
            Check(inventory.SwapWeapons() && inventory.Current == spare &&
                inventory.SwapWeapons() && inventory.Current == held &&
                SameWeaponState(held.CaptureState(), incoming) && SameWeaponState(spare.CaptureState(), spareState),
                "Both physical slots still swap without changing reload or ammunition after reuse");
            Check(inventory.ToggleFists() && inventory.FistMode && !held.enabled,
                "Full inventory can holster a reused gun before the next pickup");

            // Exercise the real crate transfer and its outgoing-floor reservation.
            // This temporary store replaces only the static test entry point; the
            // previous match store is restored before any rendered frame resumes.
            Type cratesType = typeof(AarisDeathCrateWorld);
            FieldInfo liveCrates = cratesType.GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
            object previousCrates = liveCrates.GetValue(null);
            var crateNode = new GameObject("Temporary same-model death-crate exchange", typeof(AarisDeathCrateWorld));
            crateNode.transform.SetParent(fixture, false);
            try
            {
                var crates = crateNode.GetComponent<AarisDeathCrateWorld>();
                crates.enabled = false;
                cratesType.GetField("player", Private).SetValue(crates, player.transform);
                cratesType.GetField("playerCapsule", Private).SetValue(crates, player.GetComponent<CharacterController>());
                cratesType.GetField("playerMotor", Private).SetValue(crates, player);
                var crateState = new AarisWeaponState(held.Spec, 6, 17, 0f, 0f, false, 0x34567u);
                CallPrivate(crates, "Spawn", point, held.Spec, 6, 17, 0, crateState.SpreadSeed);
                MethodInfo loot = cratesType.GetMethod("TryLootNearest", BindingFlags.Static | BindingFlags.NonPublic);
                int dropsBeforeCrate = records.Count;
                Check((bool)loot.Invoke(null, new object[] { player.transform, inventory }) &&
                    inventory.Current == held && held.enabled && !inventory.FistMode &&
                    SameWeaponState(held.CaptureState(), crateState) &&
                    SameWeaponState(spare.CaptureState(), spareState),
                    "Real same-model death-crate pickup restores the held gun from fists with exact transferred ammo");
                Check(records.Count == dropsBeforeCrate + 1 &&
                    SameWeaponState(DroppedState(records[records.Count - 1]), incoming) &&
                    ((System.Collections.IList)ReadPrivate(crates, "drops")).Count == 0 &&
                    !(bool)loot.Invoke(null, new object[] { player.transform, inventory }),
                    "Death-crate exchange reserves the old gun once and leaves no collectible ghost crate");
                int beforeDrop = records.Count;
                Check((bool)CallPrivate(world, "TryDropGun", held) && inventory.Current == spare &&
                    !inventory.HasStowedGun && SameWeaponState(spare.CaptureState(), spareState) &&
                    records.Count == beforeDrop + 1 &&
                    SameWeaponState(DroppedState(records[records.Count - 1]), crateState) &&
                    (AarisEquippedGun)ReadPrivate(battle, "equippedGun") == spare,
                    "A reused gun still drops its exact state and promotes the original back slot");
                var secondOfSameType = new AarisWeaponState(spare.Spec, 3, 15,
                    0f, Time.time + .2f, false, 0x45678u);
                Check(inventory.TryPickup(secondOfSameType, out AarisWeaponState emptySlotDrop) &&
                    emptySlotDrop == null && inventory.Current != spare &&
                    (AarisEquippedGun)ReadPrivate(inventory, "stowed") == spare &&
                    SameWeaponState(inventory.Current.CaptureState(), secondOfSameType) &&
                    SameWeaponState(spare.CaptureState(), spareState) && records.Count == beforeDrop + 1,
                    "Filling an empty spare slot with the same model keeps two independent guns and creates no ghost drop");
            }
            finally
            {
                liveCrates.SetValue(null, previousCrates);
                crateNode.SetActive(false);
                Object.Destroy(crateNode);
            }
        }

        static void VerifyDifferentModelExchange(AarisWeaponInventory inventory, AarisWeaponLootWorld world,
            Func<int, AarisWeaponState, AarisWeaponPickup> addPickup)
        {
            var held = inventory.Current;
            var spare = (AarisEquippedGun)ReadPrivate(inventory, "stowed");
            var spareState = spare.CaptureState();
            var outgoing = held.CaptureState();
            var oldMesh = held.transform.GetChild(0);
            Renderer[] effects = held.GetComponentsInChildren<Renderer>(true)
                .Where(r => !r.transform.IsChildOf(oldMesh)).ToArray();
            CallPrivate(held, "EjectCasingNow");
            CallPrivate(held, "EjectCasingNow");
            CallPrivate(held, "TriggerMuzzleFlash");
            CallPrivate(held, "ScheduleCasingEjection");
            Check(effects.Length == 14 && effects.Count(r => r.transform.parent == null && r.enabled) == 2,
                "Two active ejected casings begin in world space");
            var records = (System.Collections.IList)ReadPrivate(world, "dropped");
            int before = records.Count;
            var smg = new AarisWeaponState(AarisWeaponCatalog.Get("SMG"), 8, 28,
                Time.time + 3f, Time.time + .24f, true, 121u);
            var first = addPickup(3, smg);
            CallPrivate(world, "TakeDisplayedPickup", first, 3);
            var current = inventory.Current;
            Check(first.IsConsumed && current != held && SameWeaponState(current.CaptureState(), smg) &&
                records.Count == before + 1 && SameWeaponState(DroppedState(records[before]), outgoing) &&
                (AarisEquippedGun)ReadPrivate(inventory, "preparedEffects") == held &&
                !held.gameObject.activeSelf && !held.Configured && held.CaptureState() == null &&
                held.Magazine == 0 && held.Reserve == 0 && !held.Reloading &&
                (int)ReadPrivate(held, "pendingCasingEjections") == 0 &&
                !oldMesh.gameObject.activeSelf && !oldMesh.IsChildOf(held.transform) &&
                effects.All(r => !r.enabled && r.transform.parent == held.transform),
                "Committed exchange retires only the old 14 effects including detached brass, no ammo or mesh");

            var shotgun = new AarisWeaponState(AarisWeaponCatalog.Get("Shotgun"), 2, 9,
                Time.time + 5f, Time.time + .71f, true, 122u);
            var second = addPickup(4, shotgun);
            var floorModel = (Transform)ReadPrivate(second, "model");
            CallPrivate(world, "TakeDisplayedPickup", second, 4);
            Check(second.IsConsumed && inventory.Current == held && held.transform.GetChild(0) == floorModel &&
                (AarisEquippedGun)ReadPrivate(inventory, "preparedEffects") == current &&
                (AarisEquippedGun)ReadPrivate(inventory, "stowed") == spare &&
                (AarisEquippedGun)ReadPrivate(battle, "equippedGun") == held &&
                SameWeaponState(held.CaptureState(), shotgun) && SameWeaponState(spare.CaptureState(), spareState) &&
                records.Count == before + 2 && SameWeaponState(DroppedState(records[before + 1]), smg),
                "Two same-frame model changes preserve independent drops, spare, weapon authority and deadlines");
            Check(effects.All(r => r != null && !r.enabled && r.transform.parent == held.transform) &&
                effects.Count(r => r.sharedMaterial.name == "Aaris Shared Shotgun Shell" &&
                    Mathf.Abs(r.transform.localScale.y - .024f) < .00001f) == 10 &&
                effects.OfType<LineRenderer>().Count(r => Mathf.Abs(r.widthMultiplier - .010f) < .00001f) == 3 &&
                Mathf.Abs(((Transform)ReadPrivate(held, "muzzleFlashTransform")).localPosition.z -
                    shotgun.Spec.presentationLengthMetres * .62f) < .00001f,
                "All original effects receive the new barrel length, casing finish and shotgun tracer width");
        }

        static void VerifyConsumedPickupRebind(Transform fixture,
            AarisWeaponSpec sameSpec, AarisWeaponSpec otherSpec)
        {
            var node = new GameObject("Temporary consumed-pickup lifecycle", typeof(AarisWeaponPickup));
            node.transform.SetParent(fixture, false);
            var pickup = node.GetComponent<AarisWeaponPickup>();
            var registry = (HashSet<AarisWeaponPickup>)typeof(AarisWeaponPickup)
                .GetField("activePickups", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            int initialCount = registry.Count;
            try
            {
                Check(pickup.Initialize(new AarisWeaponState(sameSpec, 81u), 900001) &&
                    registry.Contains(pickup) && registry.Count == initialCount + 1,
                    "Initialized native pickup registers once for interaction discovery");
                var incoming = new AarisWeaponState(sameSpec, 5, 23,
                    Time.time + 3f, Time.time + .3f, true, 82u);
                Check(pickup.TryReserve(), "Lifecycle pickup has an authoritative live reservation");
                node.SetActive(false);
                Check(!registry.Contains(pickup) && registry.Count == initialCount &&
                    !(bool)CallPrivate(pickup, "RebindForStreaming", incoming, 900002),
                    "Disabling removes discovery registration and cannot recycle a reserved pickup");
                pickup.CommitConsumed();
                Check(pickup.IsConsumed && !pickup.TryReserve() &&
                    !(bool)CallPrivate(pickup, "RebindForStreaming", incoming, 900001) &&
                    !(bool)CallPrivate(pickup, "RebindForStreaming", new AarisWeaponState(otherSpec, 83u), 900002),
                    "Consumed visual cannot resurrect its old record or take another weapon model");
                Renderer[] renderers = pickup.GetComponentsInChildren<Renderer>(true);
                Check((bool)CallPrivate(pickup, "RebindForStreaming", incoming, 900002) &&
                    !pickup.IsConsumed && pickup.CandidateIndex == 900002 &&
                    ReferenceEquals(pickup.State, incoming) && !registry.Contains(pickup) &&
                    pickup.GetComponentsInChildren<Renderer>(true).SequenceEqual(renderers),
                    "Inactive consumed visual rebinds only to the new authoritative state without rebuilding renderers");
                node.SetActive(true);
                node.SetActive(true);
                Check(registry.Contains(pickup) && registry.Count == initialCount + 1 && pickup.TryReserve(),
                    "Re-enabling reused pickup restores exactly one live registration and one reservation");
                pickup.ReleaseReservation();
                node.SetActive(false);
                Check(!registry.Contains(pickup) && registry.Count == initialCount,
                    "Repeated disable removes the reused pickup's registry reference");
            }
            finally
            {
                node.SetActive(false);
                Object.Destroy(node);
            }
        }

        static void Tick()
        {
            try
            {
                if (SessionState.GetBool(Session + "Finish", false))
                {
                    if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                    SessionState.SetBool(Session + "Finish", false);
                    int errors = SessionState.GetInt(Session + "Errors", 0);
                    Note(errors == 0 ? "VERIFICATION_PASS" : "VERIFICATION_FAIL errors=" + errors);
                    if (Application.isBatchMode) EditorApplication.Exit(errors == 0 ? 0 : 1);
                    return;
                }
                if (SessionState.GetBool(Session, false) && EditorApplication.timeSinceStartup >
                    SessionState.GetFloat(Session + "Deadline", float.MaxValue))
                {
                    Note("FAIL Play Mode verification timeout");
                    Finish(true);
                    return;
                }
                if (!SessionState.GetBool(Session, false))
                {
                    if (!SessionState.GetBool(Session + "Start", false) || EditorApplication.isPlayingOrWillChangePlaymode ||
                        EditorApplication.isUpdating || EditorApplication.isCompiling) return;
                    SessionState.SetBool(Session + "Start", false);
                    stage = 0;
                    File.WriteAllText(Root + "/result.txt", "UNITY " + Application.unityVersion + "\n");
                    for (int i = 0; i < SceneManager.sceneCount; i++)
                        Check(!SceneManager.GetSceneAt(i).isDirty, "Scene has no pending edits");
                    foreach (string name in new[] { "idle", "walk", "run", "sprint", "crouch", "crouch_walk", "prone", "crawl", "punch", "jump", "jump_start", "jump_land", "shoot" })
                    {
                        string path = "Assets/Resources/AarisCharacters/Primary/Animations/" + name + ".fbx";
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                        var assets = AssetDatabase.LoadAllAssetsAtPath(path);
                        var clip = assets.OfType<AnimationClip>().FirstOrDefault(c => c.humanMotion && c.length > 0.04f && !c.name.StartsWith("__preview__"));
                        var avatar = assets.OfType<Avatar>().FirstOrDefault(a => a.isHuman && a.isValid);
                        Check(clip != null && avatar != null, name + " Humanoid import");
                    }
                    int materials = 0;
                    foreach (string guid in AssetDatabase.FindAssets("t:Material",
                        new[] { "Assets/TerrainDemoScene_URP/Prefabs/Trees" }))
                    {
                        string path = AssetDatabase.GUIDToAssetPath(guid);
                        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
                        Check(material != null && material.shader != null && material.shader.isSupported &&
                            !ShaderUtil.GetShaderMessages(material.shader).Any(m => m.severity.ToString() == "Error"),
                            "Tree material shader: " + path);
                        materials++;
                    }
                    Check(materials > 0, "Native tree materials loaded");
                    var soundClips = Resources.LoadAll<AudioClip>("SFX");
                    Check(soundClips.Length >= AarisAudioDirector.RequiredCueKeys.Count + 15 && soundClips.All(clip =>
                        clip.samples > 1000 && clip.channels == 1), "All original and recorded offline AudioClips load from Resources");
                    var glooClip = soundClips.Single(clip => clip.name == "gloo_deploy");
                    var waveform = new float[glooClip.samples];
                    Check(glooClip.GetData(waveform, 0) && waveform.Any(sample => Mathf.Abs(sample) > 0.05f),
                        "Gloo deployment clip contains audio samples");
                    if (SceneManager.GetActiveScene().path != Scene)
                        EditorSceneManager.OpenScene(Scene, OpenSceneMode.Single);
                    Check(SceneManager.GetActiveScene().path == Scene, "Native terrain scene open");
                    int missing = 0;
                    foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
                        foreach (var child in root.GetComponentsInChildren<Transform>(true))
                            missing += GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(child.gameObject);
                    Check(missing == 0, "Native scene has no missing scripts");
                    var savedPlayer = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
                    Check(savedPlayer != null, "Saved player exists");
                    Vector3 p = savedPlayer.transform.position;
                    SessionState.SetFloat(Session + "X", p.x);
                    SessionState.SetFloat(Session + "Y", p.y);
                    SessionState.SetFloat(Session + "Z", p.z);
                    SessionState.SetBool(Session, true);
                    EditorApplication.isPlaying = true;
                    return;
                }
                if (!EditorApplication.isPlaying || stage != 0) return;
                player = Object.FindFirstObjectByType<AarisThirdPersonPlayer>();
                if (player == null) return;
                var visual = player.GetComponent<AarisCharacterVisual>();
                if (visual == null || !visual.HasWorkingHumanoid) return;
                stage = 1;
                Check(player.AimCamera != null, "Play Mode player and camera");
                rig = visual.GetComponentInChildren<Animator>(true);
                Check(rig != null && rig.isHuman, "Runtime Humanoid graph active");
                var audio = player.GetComponent<AarisAudioDirector>();
                var listener = player.AimCamera.GetComponent<AudioListener>();
                Check(audio != null && audio.isActiveAndEnabled && listener != null && listener.isActiveAndEnabled &&
                    Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None).Count(item => item.isActiveAndEnabled) == 1,
                    "Gameplay has one active camera AudioListener and an audio director");
                var audioRoot = (GameObject)typeof(AarisAudioDirector).GetField("audioRoot", Private).GetValue(audio);
                var allSources = audioRoot.GetComponentsInChildren<AudioSource>();
                var ambience = allSources.Where(s => s.name == "Forest Air" ||
                    s.name == "Forest Leaf Rustle").ToArray();
                Check(ambience.Length <= 2 && ambience.All(s => s.loop && s.priority == 245 &&
                    s.clip != null && s.clip.channels == 1),
                    "Optional forest ambience uses at most two low-priority mono loops");
                var sources = allSources.Except(ambience).ToArray();
                Check(sources.Length == 19 && sources.Count(s => s.loop && s.spatialBlend == 0f) == 3 &&
                    sources.Count(s => !s.loop && s.spatialBlend == 0f) == 6 &&
                    sources.Count(s => !s.loop && s.spatialBlend == 1f) == 10,
                    "Six local voices, ten spatial world voices and three reusable local loops are pooled");
                bool Cue(string name, float blend = 0f) => sources.Any(source =>
                    source.clip != null && source.clip.name == name && source.spatialBlend == blend);
                void TickAudio() => typeof(AarisAudioDirector).GetMethod("LateUpdate", Private).Invoke(audio, null);
                var voiceKeys = (string[])typeof(AarisAudioDirector).GetField("voiceKeys", Private).GetValue(audio);
                void SettleFixtureCues()
                {
                    // These separate gameplay events are exercised in one frame.
                    // Stop the clips and retire their same-DSP-block reservations.
                    foreach (var source in sources)
                        if (!source.loop) source.Stop();
                    Array.Clear(voiceKeys, 0, voiceKeys.Length);
                }
                var drop = player.GetComponent<AarisOfflineDrop>();
                Check(drop != null && drop.Phase == AarisOfflineDrop.DropPhase.InPlane, "Audio test starts in the airplane");
                TickAudio();
                Check(Cue("plane_engine_loop"), "Airplane starts its engine audio");
                drop.OnAction();
                TickAudio();
                Check(drop.IsFreefall && Cue("jump_whoosh") && Cue("wind_rush_loop"), "Plane exit starts whoosh and freefall wind");
                typeof(AarisOfflineDrop).GetField("airborneSince", Private).SetValue(drop, Time.time - 1f);
                drop.OnAction();
                TickAudio();
                Check(drop.IsUnderCanopy && Cue("parachute_open") && Cue("canopy_glide_loop"),
                    "Parachute opening starts the local deployment cue and canopy loop");
                Vector3 dropFloor = new Vector3(SessionState.GetFloat(Session + "X", 0),
                    SessionState.GetFloat(Session + "Y", 0), SessionState.GetFloat(Session + "Z", 0));
                player.transform.position = dropFloor + Vector3.up * 0.2f;
                const float descentSpeed = 9.5f;
                typeof(AarisOfflineDrop).GetField("downwardSpeed", Private).SetValue(drop, -descentSpeed);
                typeof(AarisOfflineDrop).GetField("horizontalVelocity", Private).SetValue(drop, Vector3.zero);
                Physics.SyncTransforms();
                typeof(AarisOfflineDrop).GetMethod("MoveAirborne", Private).Invoke(drop, new object[] { 0.10f });
                Check(drop.HasLanded && player.isActiveAndEnabled &&
                    Mathf.Approximately(player.LastLandingImpactSpeed, descentSpeed),
                    "Real parachute contact transfers descent speed to the on-foot landing");
                TickAudio();
                Check(Cue("parachute_land"), "Parachute touchdown emits its cue");
                SettleFixtureCues();
                // Jump/landing audio is now driven by the authoritative motor
                // timestamps, not private AudioDirector helper methods. Advance
                // those real event edges and let LateUpdate consume them exactly
                // as gameplay does.
                var motorType = typeof(AarisThirdPersonPlayer);
                var jumpField = motorType.GetField("lastJumpStarted", Private);
                var landingField = motorType.GetField("lastLanding", Private);
                float savedJumpTime = player.LastJumpStartedTime;
                float savedLandingTime = player.LastLandingTime;
                jumpField.SetValue(player,
                    Mathf.Max(Time.unscaledTime, player.LastJumpStartedTime + 0.01f));
                TickAudio();
                Check(Cue("jump_start"), "Ground jump uses the local feedback pool");
                SettleFixtureCues();
                // Parachute touchdown intentionally consumes the current
                // landing timestamp to suppress a duplicate generic thud.
                // Advance by a strict edge so this verifies the NEXT landing.
                landingField.SetValue(player,
                    Mathf.Max(Time.unscaledTime, player.LastLandingTime + 0.01f));
                TickAudio();
                Check(Cue("impactSoft_heavy_000"),
                    "Ground landing resolves to the CC0 soft-impact clip in the local feedback pool");
                // Synthetic audio edges must not contaminate the later stance
                // graph: restore the real motor timeline from parachute landing.
                jumpField.SetValue(player, savedJumpTime);
                landingField.SetValue(player, savedLandingTime);
                AarisAudioDirector.GunShot("SMG", "", player.transform.position);
                AarisAudioDirector.BulletImpact(player.transform.position);
                Check(Cue("smg_shot") && Cue("bullet_impact", 1f),
                    "Local gunfire and spatial bullet impact use their separate pools");
                Physics.SyncTransforms();
                battle = player.GetComponent<AarisBattleActions>();
                wall = player.GetComponent<AarisOfflineGlooWall>();
                Check(battle != null && wall != null, "Combat and Gloo on saved player");
                var capsule = player.GetComponent<CharacterController>();
                Physics.SyncTransforms();
                if (capsule != null && capsule.enabled && !capsule.isGrounded)
                    capsule.Move(Vector3.down * 0.12f);
                Physics.SyncTransforms();
                Check(capsule != null && capsule.enabled && capsule.isGrounded,
                    "Player is physically grounded before stance pose checks");
                VerifyStarterLootSelection();
                VerifyPreparedEffects();
                // Stance geometry is a settled-pose assertion, not a landing
                // transition assertion. Expire the one-shot motor edges so the
                // 280 ms touchdown playable cannot mask crouch/prone weights.
                jumpField.SetValue(player, -10f);
                landingField.SetValue(player, -10f);

                float Pose(float crouch, float prone)
                {
                    var type = typeof(AarisCharacterVisual);
                    type.GetField("crouchBlend", Private).SetValue(visual, crouch);
                    type.GetField("proneBlend", Private).SetValue(visual, prone);
                    type.GetField("airborneBlend", Private).SetValue(visual, 0f);
                    var lateUpdate = type.GetMethod("LateUpdate", Private);
                    lateUpdate.Invoke(visual, null);
                    // Evaluate the newly requested mixer pose, then run the
                    // same LateUpdate post-pass Unity uses after animation:
                    // foot planting, capsule headroom and prone chest correction.
                    ((PlayableGraph)type.GetField("graph", Private).GetValue(visual)).Evaluate(0f);
                    lateUpdate.Invoke(visual, null);
                    return HeadHeight();
                }
                var standing = Pose(0f, 0f);
                Check(battle.ToggleCrouch(), "Crouch accepted");
                var crouched = Pose(1f, 0f);
                Note($"POSE standingHead={standing:F3} crouchHead={crouched:F3}");
                Check(crouched < standing - 0.05f, "Crouch lowers avatar head");
                Check(battle.ToggleProne(), "Prone accepted");
                var proneHead = Pose(0f, 1f);
                Vector3 torso = rig.GetBoneTransform(HumanBodyBones.Head).position - rig.GetBoneTransform(HumanBodyBones.Hips).position;
                Note($"POSE proneHead={proneHead:F3} torsoVertical={Mathf.Abs(torso.normalized.y):F3}");
                Check(Mathf.Abs(torso.normalized.y) < 0.65f, "Prone torso is near horizontal");
                Check(battle.TryStand(), "Stand accepted");

                var dummy = new GameObject("Aaris smoke punch target");
                dummy.transform.position = player.transform.position + player.transform.forward * 0.9f + Vector3.up * 1.15f;
                dummy.AddComponent<SphereCollider>().radius = 0.2f;
                var health = dummy.AddComponent<AarisOfflineHealth>();
                float hp = health.CurrentHealth;
                Physics.SyncTransforms();
                var attackTick = typeof(AarisBattleActions).GetMethod("Update", Private);
                var contact = typeof(AarisBattleActions).GetField("punchContactTime", Private);
                battle.SetFireHeld(true);
                attackTick.Invoke(battle, null);
                battle.SetFireHeld(false);
                Check(health.CurrentHealth == hp && (float)contact.GetValue(battle) > Time.time, "Punch schedules contact");
                contact.SetValue(battle, Time.time);
                attackTick.Invoke(battle, null);
                Check(health.CurrentHealth < hp, "Punch contact damages receiver after release");
                // Weapon changes must invalidate attacks scheduled by the previous state.
                var nextAttack = typeof(AarisBattleActions).GetField("nextAttack", Private);
                nextAttack.SetValue(battle, 0f);
                battle.SetFireHeld(true);
                attackTick.Invoke(battle, null);
                battle.SetFireHeld(false);
                float beforeSwitch = health.CurrentHealth;
                battle.Equip(null);
                if ((float)contact.GetValue(battle) >= 0f) contact.SetValue(battle, Time.time);
                attackTick.Invoke(battle, null);
                Check(health.CurrentHealth == beforeSwitch, "Weapon switch cancels pending punch damage");
                foreach (bool disable in new[] { false, true })
                {
                    nextAttack.SetValue(battle, 0f);
                    battle.SetFireHeld(true);
                    attackTick.Invoke(battle, null);
                    battle.SetFireHeld(false);
                    float beforeCancel = health.CurrentHealth;
                    if (disable) battle.enabled = false;
                    else typeof(AarisBattleActions).GetMethod("OnApplicationPause", Private).Invoke(battle, new object[] { true });
                    if ((float)contact.GetValue(battle) >= 0f) contact.SetValue(battle, Time.time);
                    attackTick.Invoke(battle, null);
                    if (disable) battle.enabled = true;
                    Check(health.CurrentHealth == beforeCancel,
                        disable ? "Disable cancels pending punch damage" : "Pause cancels pending punch damage");
                }
                Object.DestroyImmediate(dummy);

                var valid = typeof(AarisOfflineGlooWall).GetField("placementValid", Private);
                var view = player.AimCamera.transform;
                Quaternion saved = view.rotation;
                walls = wall.Count;
                for (int i = 0; i < 8; i++)
                {
                    view.rotation = Quaternion.Euler(18f, saved.eulerAngles.y + i * 45f, 0f);
                    wall.BeginAim();
                    if ((bool)valid.GetValue(wall)) break;
                    wall.CancelAim();
                }
                Check(wall.Aiming && (bool)valid.GetValue(wall), "Gloo has supported placement on native map");
                var obstacle = new GameObject("Aaris smoke Gloo obstacle");
                obstacle.transform.position = player.transform.position + Vector3.ProjectOnPlane(view.forward, Vector3.up).normalized * 1.4f + Vector3.up;
                obstacle.AddComponent<BoxCollider>().size = Vector3.one * 0.8f;
                Physics.SyncTransforms();
                wall.ReleaseAndDeploy();
                Check(wall.Count == walls, "Blocked Gloo retained inventory");
                Check(!Cue("gloo_deploy"), "Blocked Gloo stays silent");
                Object.DestroyImmediate(obstacle);
                Physics.SyncTransforms();
                wall.BeginAim();
                wall.ReleaseAndDeploy();
                view.rotation = saved;
                Check(wall.Count == walls - 1, "Valid Gloo consumed exactly one wall");
                Check(Cue("gloo_deploy"), "Successful Gloo deployment emits its cue");
                var cover = Object.FindFirstObjectByType<AarisGlooWallHealth>();
                Check(cover != null && cover.GetComponent<BoxCollider>() != null, "Gloo has a solid collider and health");

                var overlay = Object.FindFirstObjectByType<AarisMobilePerfOverlay>();
                var vehicles = Object.FindFirstObjectByType<AarisVehicleWorld>();
                Check(overlay != null && vehicles != null, "Native overlay and vehicle manager started");
                var overlayType = typeof(AarisMobilePerfOverlay);
                overlayType.GetMethod("StartCapture", Private).Invoke(overlay, new object[] { 120 });
                overlayType.GetField("captureStartsAt", Private).SetValue(overlay, Time.unscaledTime);
                overlayType.GetMethod("Update", Private).Invoke(overlay, null);
                Check((AarisVehicleWorld)overlayType.GetField("vehicleWorld", Private).GetValue(overlay) == vehicles,
                    "Capture reads counters from the active vehicle manager");
                overlayType.GetMethod("FinishCapture", Private).Invoke(overlay, null);

                var feedback = player.GetComponent<AarisCombatFeedbackHUD>();
                var feedbackType = typeof(AarisCombatFeedbackHUD);
                var feedbackRoot = (RectTransform)feedbackType.GetField("canvasRect", Private).GetValue(feedback);
                Check(feedbackRoot.parent == null, "Combat HUD is a screen-space root");
                var popupIndex = feedbackType.GetField("numberIndex", Private);
                var popupOrigins = (Vector2[])feedbackType.GetField("numberOrigin", Private).GetValue(feedback);
                int beforePopup = (int)popupIndex.GetValue(feedback);
                int activeBefore = (int)ReadPrivate(feedback, "activeNumberCount");
                bool detailed = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_DIR")) &&
                    Environment.GetEnvironmentVariable("AARIS_COMPACT_HUD_QA") != "1";
                var style = feedbackType.Assembly.GetType("Aaris.MapReview.AarisMobileHudStyle", true);
                Check((bool)style.GetField("DetailedHud", BindingFlags.Static | BindingFlags.NonPublic)
                    .GetValue(null) == detailed && feedback.isActiveAndEnabled,
                    "Combat feedback is active in the requested HUD mode");
                Quaternion savedPlayerRotation = player.transform.rotation;
                player.transform.rotation = Quaternion.Euler(0f, 95f, 0f) * savedPlayerRotation;
                // Both HUDs show confirmed visible damage. A hit behind the
                // camera must leave the pool untouched, even during a turn.
                Vector3 behind = player.AimCamera.transform.position - player.AimCamera.transform.forward * 16f;
                AarisCombatFeedbackHUD.NotifyOutgoingDamage(player.gameObject, 7f, false, behind);
                bool ignoredBehind = (int)popupIndex.GetValue(feedback) == beforePopup &&
                    (int)ReadPrivate(feedback, "activeNumberCount") == activeBefore;
                bool occupied = ((float[])ReadPrivate(feedback, "numberUntil"))[beforePopup] != 0f;
                Vector3 visibleHit = player.AimCamera.ViewportToWorldPoint(new Vector3(.5f, .5f, 16f));
                AarisCombatFeedbackHUD.NotifyOutgoingDamage(player.gameObject, 11f, false, visibleHit);
                player.transform.rotation = savedPlayerRotation;
                Check(ignoredBehind, "Damage behind the camera leaves the popup pool untouched");
                var popup = ((UnityEngine.UI.Text[])ReadPrivate(feedback, "numbers"))[beforePopup];
                Check((int)popupIndex.GetValue(feedback) == (beforePopup + 1) % popupOrigins.Length &&
                    (int)ReadPrivate(feedback, "activeNumberCount") == activeBefore + (occupied ? 0 : 1) &&
                    popup.gameObject.activeSelf && popup.text == "11" &&
                    feedbackRoot.rect.Contains(popupOrigins[beforePopup]),
                    "Visible damage popup stays on the HUD when the player turns");

                VerifyCameraClearsTheRenderedPath();
                Note("PLAY_SMOKE_COMPLETE");
                Finish(false);
            }
            catch (Exception e)
            {
                Note("STOP " + e.GetType().Name + " " + e.Message);
                Finish(true);
            }
        }
    }
}
