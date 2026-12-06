#if UNITY_EDITOR
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        // Three combinations on the existing physical floor. All observed
        // movement comes from ordinary motor Update and CharacterController
        // contact. Public press/release and SwapWeapons own combat authority.
        private static readonly string[] TransitionMotorFields = {
            "yaw", "pitch", "horizontalVelocity", "verticalVelocity", "moveInput",
            "jumpButtonHeld", "jumpUntil", "running", "editorLocomotionQAEnabled",
            "editorLocomotionQAInput"
        };
        private static object[] transitionSavedMotor;
        private static AarisEquippedGun transitionPrimary, transitionSecondary, transitionObservedGun;
        private static AarisWeaponState transitionSavedPrimary, transitionSavedSecondary, transitionStowedAfterSwap;
        private static Vector3 transitionSavedPosition, transitionStagePosition, transitionJumpPosition, transitionSwapPosition;
        private static Quaternion transitionSavedRotation;
        private static float transitionSavedCombatDeadline, transitionStarted, transitionStageStarted;
        private static float transitionObservedDeadline, transitionPreviousJump, transitionJumpPeak;
        private static int transitionStage, transitionFrames, transitionAirFrames;
        private static int transitionMagazine, transitionReserve, transitionSequence;

        private static void BeginStanceWeaponTransitions()
        {
            Require(fixture != null && inventory != null && inventory.HasGun && inventory.HasStowedGun &&
                !inventory.FistMode && !inventory.Aiming && battle != null && !battle.FireHeld &&
                battle.Stance == AarisBattleActions.PlayerStance.Standing && !battle.IsStanceTransitioning &&
                !gloo.Aiming && !tactical.GrenadeAiming && health != null && !health.IsDead &&
                capsule != null && capsule.enabled, "STANCE_WEAPON_FIXTURE_REQUIRES_IDLE_TWO_GUN_PLAYER");
            transitionPrimary = inventory.Current;
            transitionSecondary = (AarisEquippedGun)Read(inventory, "stowed");
            Require(transitionSecondary != null && transitionSecondary != transitionPrimary &&
                transitionPrimary.enabled && !transitionSecondary.enabled &&
                !transitionPrimary.Reloading && !transitionSecondary.Reloading &&
                transitionPrimary.Spec.magazineSize >= 3 && transitionSecondary.Spec.magazineSize >= 1,
                "STANCE_WEAPON_FIXTURE_REQUIRES_TWO_SETTLED_AUTHORED_GUNS");
            transitionSavedPrimary = transitionPrimary.CaptureState();
            transitionSavedSecondary = transitionSecondary.CaptureState();
            transitionSavedCombatDeadline = (float)Read(battle, "nextAttack");
            transitionSavedPosition = motor.transform.position;
            transitionSavedRotation = motor.transform.rotation;
            transitionSavedMotor = new object[TransitionMotorFields.Length];
            for (int i = 0; i < TransitionMotorFields.Length; i++)
                transitionSavedMotor[i] = Read(motor, TransitionMotorFields[i]);
            // Configure legal fresh ammunition only during fixture setup;
            // retain both authored specs and their actual imported gun models.
            transitionPrimary.Configure(new AarisWeaponState(transitionSavedPrimary.Spec, 0x519A001u));
            transitionSecondary.Configure(new AarisWeaponState(transitionSavedSecondary.Spec, 0x519A002u));
            battle.Equip(transitionPrimary);
            motor.SetJumpHeld(false);
            PlacePlayer(movementOrigin + new Vector3(-10f, .08f, 0f));
            Require(battle.TrySetStance(AarisBattleActions.PlayerStance.Crouching), "CROUCH_INPUT_REJECTED");
            transitionStarted = Time.time;
            SetTransitionStage(0);
            phaseStarted = Time.time; phase = 19;
        }

        private static void SetTransitionStage(int value)
        {
            transitionStage = value; transitionFrames = 0;
            transitionStageStarted = Time.time;
            transitionStagePosition = motor.transform.position;
        }

        private static float TransitionPlanar(Vector3 value) => new Vector2(value.x, value.z).magnitude;

        private static bool SameTransitionWeapon(AarisEquippedGun gun, AarisWeaponState expected)
        {
            AarisWeaponState actual = gun.CaptureState();
            return actual.Spec == expected.Spec && actual.Magazine == expected.Magazine &&
                actual.Reserve == expected.Reserve && actual.ReloadUntil == expected.ReloadUntil &&
                actual.NextShotAt == expected.NextShotAt && actual.Reloading == expected.Reloading &&
                actual.SpreadSeed == expected.SpreadSeed;
        }

        private static void TransitionFireTap(AarisEquippedGun gun)
        {
            Require(inventory.Current == gun && battle.IsArmed && !gun.Reloading && !battle.FireHeld &&
                Time.time >= (float)Read(gun, "NextFireTime") && Time.time >= (float)Read(battle, "nextAttack"),
                "TRANSITION_SHOT_NOT_READY");
            int magazine = gun.Magazine, reserve = gun.Reserve, sequence = battle.AttackSequence;
            float acceptedAt = Time.time;
            battle.SetFireHeld(true);
            battle.SetFireHeld(false);
            transitionObservedDeadline = (float)Read(gun, "NextFireTime");
            Require(gun.Magazine == magazine - 1 && gun.Reserve == reserve &&
                battle.AttackSequence == sequence + 1 && !battle.FireHeld &&
                transitionObservedDeadline > acceptedAt &&
                Mathf.Abs(transitionObservedDeadline - acceptedAt - gun.Spec.ShotInterval) < .001f &&
                (float)Read(battle, "nextAttack") == transitionObservedDeadline,
                "PUBLIC_TRANSITION_FIRE_DID_NOT_ACCEPT_EXACTLY_ONE_ROUND_AND_AUTHORED_COOLDOWN");
            transitionObservedGun = gun;
            transitionMagazine = gun.Magazine; transitionReserve = gun.Reserve;
            transitionSequence = battle.AttackSequence;
        }

        private static void RequireTransitionShotSettled()
        {
            Require(transitionObservedGun != null && transitionObservedGun.Magazine == transitionMagazine &&
                transitionObservedGun.Reserve == transitionReserve && battle.AttackSequence == transitionSequence &&
                (float)Read(transitionObservedGun, "NextFireTime") == transitionObservedDeadline && !battle.FireHeld,
                "RELEASED_TRANSITION_PRESS_REPLAYED_OR_MUTATED_GUN_STATE");
        }

        private static void StanceWeaponTransitions()
        {
            Require(Time.time - transitionStarted < 25f, "STANCE_WEAPON_TRANSITION_TIMEOUT");
            Require(motor.isActiveAndEnabled && capsule.enabled && !health.IsDead &&
                inventory.Current == (transitionStage < 8 ? transitionPrimary : transitionSecondary),
                "STANCE_WEAPON_FIXTURE_AUTHORITY_OR_SLOT_CHANGED");
            transitionFrames++;
            Vector3 position = motor.transform.position;
            float travel = TransitionPlanar(position - transitionStagePosition);
            if (transitionStage == 0)
            {
                if (transitionFrames < 3 || !capsule.isGrounded || battle.IsStanceTransitioning) return;
                Require(battle.MovementStance == AarisBattleActions.PlayerStance.Crouching &&
                    capsule.height > 1.05f && capsule.height < 1.25f, "REAL_CROUCH_CAPSULE_DID_NOT_SETTLE");
                motor.SetEditorLocomotionQAInput(Vector2.up);
                SetTransitionStage(1);
            }
            else if (transitionStage == 1)
            {
                Require(capsule.isGrounded && battle.MovementStance == AarisBattleActions.PlayerStance.Crouching,
                    "CROUCH_FIRE_LEFT_GROUNDED_STANCE");
                if (transitionFrames < 3 || travel < .4f || Time.time - transitionStageStarted < .25f) return;
                Require(TransitionPlanar(capsule.velocity) > 1f, "CROUCH_FIRE_HAS_NO_NATIVE_MOVEMENT");
                TransitionFireTap(transitionPrimary);
                SetTransitionStage(2);
            }
            else if (transitionStage == 2)
            {
                RequireTransitionShotSettled();
                Require(capsule.isGrounded && battle.Stance == AarisBattleActions.PlayerStance.Crouching,
                    "ACCEPTED_CROUCH_SHOT_CHANGED_STANCE");
                if (transitionFrames < 2 || Time.time < transitionObservedDeadline + .02f) return;
                Check(travel > .1f, "Crouch-fire accepts one public tap while the real capsule keeps moving",
                    transitionPrimary.Spec.id + "; native frames=" + transitionFrames + "; follow-through metres=" + travel);
                Require(battle.TryStand(), "JUMP_SHOT_CANNOT_STAND_ON_CLEAR_FLOOR");
                SetTransitionStage(3);
            }
            else if (transitionStage == 3)
            {
                if (transitionFrames < 3 || !capsule.isGrounded || battle.IsStanceTransitioning) return;
                Require(battle.Stance == AarisBattleActions.PlayerStance.Standing, "JUMP_SHOT_STANCE_NOT_STANDING");
                motor.ToggleAutoSprint();
                Require(motor.IsAutoSprinting, "JUMP_SHOT_SPRINT_NOT_ACCEPTED");
                SetTransitionStage(4);
            }
            else if (transitionStage == 4)
            {
                Require(capsule.isGrounded, "JUMP_SHOT_RAN_OFF_FIXTURE");
                if (transitionFrames < 3 || travel < 1f || Time.time - transitionStageStarted < .4f) return;
                Require(TransitionPlanar(capsule.velocity) > 4f, "JUMP_SHOT_HAS_NO_REAL_TAKEOFF_MOMENTUM");
                transitionPreviousJump = motor.LastJumpStartedTime;
                transitionJumpPosition = position; transitionJumpPeak = 0f; transitionAirFrames = 0;
                motor.SetJumpHeld(true);
                SetTransitionStage(5);
            }
            else if (transitionStage == 5)
            {
                Require(Time.time - transitionStageStarted < 2f, "PUBLIC_JUMP_NEVER_LEFT_PHYSICAL_SUPPORT");
                if (capsule.isGrounded) return;
                Require(motor.LastJumpStartedTime > transitionPreviousJump &&
                    position.y > transitionJumpPosition.y + .08f, "AIR_SHOT_HAS_NO_NATIVE_JUMP_ASCENT");
                Vector3 momentum = (Vector3)Read(motor, "horizontalVelocity");
                Require(TransitionPlanar(momentum) > 4f, "JUMP_SHOT_LOST_TAKEOFF_MOMENTUM");
                TransitionFireTap(transitionPrimary);
                Require(!capsule.isGrounded && (Vector3)Read(motor, "horizontalVelocity") == momentum &&
                    motor.transform.position == position, "FIRE_INPUT_MOVED_OR_STOPPED_AIRBORNE_MOTOR");
                transitionAirFrames = 1; transitionJumpPeak = position.y - transitionJumpPosition.y;
                SetTransitionStage(6);
            }
            else if (transitionStage == 6)
            {
                RequireTransitionShotSettled();
                transitionJumpPeak = Mathf.Max(transitionJumpPeak, position.y - transitionJumpPosition.y);
                if (!capsule.isGrounded) { transitionAirFrames++; return; }
                Check(transitionAirFrames >= 2 && transitionFrames >= 2 && travel > .35f &&
                    transitionJumpPeak > .25f && transitionJumpPeak < 1.2f,
                    "Airborne public fire accepts one round and retains native jump travel through landing",
                    transitionPrimary.Spec.id + "; airborne frames=" + transitionAirFrames +
                    "; apex metres=" + transitionJumpPeak + "; after-shot travel metres=" + travel);
                motor.SetJumpHeld(false); motor.CancelAutoSprint();
                SetTransitionStage(7);
            }
            else if (transitionStage == 7)
            {
                RequireTransitionShotSettled();
                Require(capsule.isGrounded, "MOVING_SWAP_LEFT_SUPPORT");
                if (transitionFrames < 3 || travel < .6f || Time.time < transitionObservedDeadline + .02f) return;
                Require(TransitionPlanar(capsule.velocity) > 2f, "MOVING_SWAP_HAS_NO_NATIVE_DISPLACEMENT");
                // Give the outgoing gun a real live cooldown, then draw the
                // other physical slot while locomotion input remains held.
                TransitionFireTap(transitionPrimary);
                transitionStowedAfterSwap = transitionPrimary.CaptureState();
                AarisWeaponState incoming = transitionSecondary.CaptureState();
                Vector3 momentum = (Vector3)Read(motor, "horizontalVelocity");
                Vector2 intent = (Vector2)Read(motor, "moveInput");
                transitionSwapPosition = position;
                Require(inventory.SwapWeapons() && inventory.Current == transitionSecondary &&
                    (AarisEquippedGun)Read(inventory, "stowed") == transitionPrimary &&
                    transitionSecondary.enabled && !transitionPrimary.enabled && battle.IsArmed &&
                    (AarisEquippedGun)Read(battle, "equippedGun") == transitionSecondary &&
                    SameTransitionWeapon(transitionPrimary, transitionStowedAfterSwap) &&
                    SameTransitionWeapon(transitionSecondary, incoming) &&
                    (Vector3)Read(motor, "horizontalVelocity") == momentum &&
                    (Vector2)Read(motor, "moveInput") == intent && motor.transform.position == position,
                    "PUBLIC_MOVING_SWAP_LOST_SLOT_STATE_COOLDOWN_OR_MOMENTUM");
                TransitionFireTap(transitionSecondary);
                SetTransitionStage(8);
            }
            else if (transitionStage == 8)
            {
                RequireTransitionShotSettled();
                Require(SameTransitionWeapon(transitionPrimary, transitionStowedAfterSwap),
                    "STOWED_GUN_COOLDOWN_OR_AMMO_CHANGED_AFTER_MOVING_SWAP");
                if (transitionFrames < 3 || travel < .5f) return;
                Check(capsule.isGrounded && TransitionPlanar(capsule.velocity) > 1f &&
                    TransitionPlanar(position - transitionSwapPosition) > .5f,
                    "Moving public weapon swap preserves both gun states and accepts the new gun immediately",
                    transitionPrimary.Spec.id + " -> " + transitionSecondary.Spec.id +
                    "; native frames=" + transitionFrames + "; follow-through metres=" + travel);
                motor.SetEditorLocomotionQAInput(Vector2.zero); motor.CancelAutoSprint();
                SetTransitionStage(9);
            }
            else
            {
                Require(transitionStage == 9, "UNKNOWN_STANCE_WEAPON_STAGE");
                RequireTransitionShotSettled();
                if (transitionFrames < 2 || !capsule.isGrounded || TransitionPlanar(capsule.velocity) > .05f) return;
                CleanupStanceWeaponTransitions();
                phaseStarted = Time.time; tacticalActionStep = 0; phase = 12;
            }
        }

        private static void CleanupStanceWeaponTransitions()
        {
            if (transitionSavedPrimary == null || transitionPrimary == null) return;
            Require(inventory != null && battle != null && motor != null && capsule != null,
                "TRANSITION_CLEANUP_LOST_PLAYER");
            motor.SetJumpHeld(false); motor.CancelAutoSprint();
            motor.SetEditorLocomotionQAInput(Vector2.zero);
            inventory.InterruptForTacticalAction();
            if (inventory.Current == transitionSecondary)
                Require(inventory.SwapWeapons(), "TRANSITION_CLEANUP_CANNOT_RESTORE_SLOTS");
            Require(inventory.Current == transitionPrimary &&
                (AarisEquippedGun)Read(inventory, "stowed") == transitionSecondary,
                "TRANSITION_CLEANUP_SLOT_IDENTITY_CHANGED");
            transitionPrimary.Configure(transitionSavedPrimary);
            transitionSecondary.Configure(transitionSavedSecondary);
            battle.Equip(transitionPrimary);
            Set(battle, "nextAttack", transitionSavedCombatDeadline);
            Require(battle.TryStand(), "TRANSITION_CLEANUP_CANNOT_RESTORE_STANCE");
            capsule.enabled = false;
            motor.transform.SetPositionAndRotation(transitionSavedPosition, transitionSavedRotation);
            capsule.enabled = true;
            if (transitionSavedMotor != null)
                for (int i = 0; i < TransitionMotorFields.Length; i++)
                    Set(motor, TransitionMotorFields[i], transitionSavedMotor[i]);
            motor.ResetCameraAfterVehicle();
            Physics.SyncTransforms();
            Require(SameTransitionWeapon(transitionPrimary, transitionSavedPrimary) &&
                SameTransitionWeapon(transitionSecondary, transitionSavedSecondary),
                "TRANSITION_CLEANUP_DID_NOT_RESTORE_CAPTURED_GUN_STATES");
            // Real accepted attack sequences and jump/contact history remain
            // observed facts. Fixture ammo, slots, input and pose are restored.
            transitionSavedPrimary = transitionSavedSecondary = transitionStowedAfterSwap = null;
            transitionPrimary = transitionSecondary = transitionObservedGun = null;
            transitionSavedMotor = null;
        }
    }
}
#endif
