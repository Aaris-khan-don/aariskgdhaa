#if UNITY_EDITOR
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Phase 18: genuine public input calls plus ordinary future frames.
    // A public weapon-state fixture provides a deterministic remaining cooldown;
    // no private fire queue, contact deadline, Time value or Update is fabricated.
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private static AarisEquippedGun bufferedGun;
        private static AarisWeaponState bufferedSavedWeapon;
        private static AarisWeaponSpec bufferedSemiSpec;
        private static float bufferedSavedCombatDeadline;
        private static GameObject bufferedVictimObject;
        private static AarisOfflineHealth bufferedVictim;
        private static int bufferedStage, bufferedAction, bufferedFrames;
        private static int bufferedMagazine, bufferedReserve, bufferedSequence;
        private static int bufferedVictimHits, bufferedVictimForeignHits, bufferedHitsBefore;
        private static float bufferedStarted, bufferedWaitUntil, bufferedContactAt;
        private static float bufferedCombatDeadline, bufferedGunDeadline, bufferedVictimHealth;

        private static void BeginBufferedActionCancellation()
        {
            Require(fixture != null && inventory != null && inventory.HasGun && !inventory.FistMode &&
                !inventory.Aiming && battle != null && !battle.FireHeld && health != null && !health.IsDead,
                "BUFFERED_ACTION_FIXTURE_REQUIRES_ALIVE_IDLE_ARMED_PLAYER");
            PlacePlayer(movementOrigin + new Vector3(-10f, .08f, 0f));
            Require(battle.TryStand(), "BUFFERED_ACTION_FIXTURE_CANNOT_STAND");
            bufferedGun = inventory.Current;
            Require(!bufferedGun.Reloading, "BUFFERED_ACTION_FIXTURE_REQUIRES_SETTLED_WEAPON_STATE");
            bufferedSavedWeapon = bufferedGun.CaptureState();
            bufferedSavedCombatDeadline = (float)Read(battle, "nextAttack");
            bufferedSemiSpec = AarisWeaponCatalog.Get("Pistol");
            Require(bufferedSemiSpec != null && bufferedSemiSpec.Valid && !bufferedSemiSpec.automatic &&
                bufferedSemiSpec.magazineSize >= 3 && bufferedSemiSpec.reserveAmmo > 0,
                "AUTHORED_SEMI_AUTOMATIC_FIXTURE_SPEC_MISSING");
            bufferedStarted = Time.time;
            bufferedVictimHits = bufferedVictimForeignHits = 0;
            bufferedAction = 0;
            phaseStarted = Time.time;
            phase = 18;
            BeginBufferedSemiCase();
        }

        private static void ClearBufferedTacticalAim()
        {
            tactical.SetGrenadeAim(false);
            gloo.CancelAim();
        }

        private static void ActivateBufferedTacticalAim(int choice)
        {
            if (choice == 0) gloo.BeginAim();
            else tactical.SetGrenadeAim(true);
            Require(choice == 0 ? gloo.Aiming : tactical.GrenadeAiming,
                choice == 0 ? "BUFFERED_ACTION_GLOO_AIM_NOT_ACCEPTED" : "BUFFERED_ACTION_GRENADE_AIM_NOT_ACCEPTED");
        }

        private static string BufferedAimName(int choice) => choice == 0 ? "gloo" : "grenade";

        private static void BeginBufferedSemiCase()
        {
            ClearBufferedTacticalAim();
            // This is a legal captured/picked-up gun state with eighty
            // milliseconds of an existing shot cooldown remaining. The authored
            // Pistol's spec and global Unity time are never modified. Using a
            // remaining deadline avoids requiring the software renderer to hit
            // one particular 160ms input window between observation frames.
            bufferedGun.Configure(new AarisWeaponState(bufferedSemiSpec,
                bufferedSemiSpec.magazineSize, bufferedSemiSpec.reserveAmmo,
                0f, Time.time + .08f, false, (uint)(0xB0F00010 + bufferedAction)));
            battle.Equip(bufferedGun);
            bufferedMagazine = bufferedGun.Magazine; bufferedReserve = bufferedGun.Reserve;
            bufferedSequence = battle.AttackSequence;
            battle.SetFireHeld(true);
            battle.SetFireHeld(false);
            Require((bool)Read(battle, "semiShotQueued") && (float)Read(battle, "fireBufferUntil") > Time.time &&
                !battle.FireHeld && bufferedGun.Magazine == bufferedMagazine && battle.AttackSequence == bufferedSequence,
                "REAL_SEMI_TRIGGER_DID_NOT_CREATE_PENDING_COOLDOWN_BUFFER");
            bufferedCombatDeadline = (float)Read(battle, "nextAttack");
            bufferedGunDeadline = (float)Read(bufferedGun, "NextFireTime");
            Require(bufferedCombatDeadline > Time.time && bufferedGunDeadline > Time.time,
                "SEMI_FIXTURE_HAS_NO_LIVE_COOLDOWN_TO_PRESERVE");
            ActivateBufferedTacticalAim(bufferedAction);
            Check(!battle.FireHeld && !(bool)Read(battle, "semiShotQueued") &&
                (float)Read(battle, "fireBufferUntil") == 0f && (float)Read(battle, "punchContactTime") < 0f &&
                (float)Read(battle, "nextAttack") == bufferedCombatDeadline &&
                (float)Read(bufferedGun, "NextFireTime") == bufferedGunDeadline,
                "Tactical aim revokes a real buffered semi-auto press without erasing either cooldown",
                BufferedAimName(bufferedAction));
            bufferedWaitUntil = Mathf.Max(bufferedCombatDeadline, bufferedGunDeadline, Time.time + .16f) + .12f;
            bufferedFrames = 0; bufferedStage = 0;
        }

        private static void BufferedActionCancellation()
        {
            Require(Time.time - bufferedStarted < 20f, "BUFFERED_ACTION_CANCELLATION_TIMEOUT");
            Require(bufferedGun != null && inventory.Current == bufferedGun, "BUFFERED_ACTION_OWNED_GUN_CHANGED");
            bufferedFrames++;
            if (bufferedStage == 0)
            {
                Require(bufferedGun.Magazine == bufferedMagazine && bufferedGun.Reserve == bufferedReserve &&
                    battle.AttackSequence == bufferedSequence, "TACTICAL_AIM_REPLAYED_CANCELED_SEMI_FIRE");
                if (Time.time < bufferedWaitUntil || bufferedFrames < 2) return;
                Check(true, "Canceled semi-auto action stays silent through natural frames after its deadline",
                    BufferedAimName(bufferedAction) + "; frames=" + bufferedFrames);
                ClearBufferedTacticalAim();
                if (++bufferedAction < 2) { BeginBufferedSemiCase(); return; }
                BeginBufferedPunchControl();
            }
            else if (bufferedStage == 1)
            {
                if (Time.time < bufferedWaitUntil || bufferedFrames < 2) return;
                Check(bufferedVictim != null && bufferedVictim.CurrentHealth < bufferedVictimHealth &&
                    bufferedVictimHits == 1 && bufferedVictimForeignHits == 0,
                    "Uncanceled public punch reaches its real native victim after the authored contact delay");
                bufferedAction = 0;
                bufferedStage = 2;
            }
            else if (bufferedStage == 2)
            {
                if (Time.time < (float)Read(battle, "nextAttack") + .02f) return;
                BeginBufferedPunchCase();
            }
            else if (bufferedStage == 3)
            {
                Require(bufferedVictim != null && bufferedVictim.CurrentHealth == bufferedVictimHealth &&
                    bufferedVictimHits == bufferedHitsBefore && bufferedVictimForeignHits == 0 &&
                    battle.AttackSequence == bufferedSequence,
                    "TACTICAL_AIM_REPLAYED_CANCELED_PUNCH_CONTACT");
                if (Time.time < bufferedWaitUntil || bufferedFrames < 2) return;
                Check(true, "Canceled punch produces no delayed native hit during tactical aim",
                    BufferedAimName(bufferedAction) + "; frames=" + bufferedFrames);
                ClearBufferedTacticalAim();
                if (++bufferedAction < 2) { bufferedStage = 2; return; }
                DisposeBufferedVictim();
                Require(inventory.ToggleFists() && !inventory.FistMode, "BUFFERED_ACTION_FAILED_TO_RESTORE_GUN_MODE");
                VerifyAcceptedWeaponActionAuthority();
                CleanupBufferedActionCancellation();
                PlacePlayer(movementOrigin + new Vector3(-10f, .08f, 0f));
                phaseStarted = Time.time; tacticalActionStep = 0; phase = 12;
            }
        }

        private static void BeginBufferedPunchControl()
        {
            Require(inventory.ToggleFists() && inventory.FistMode, "BUFFERED_ACTION_FISTS_NOT_ACCEPTED");
            bufferedVictimObject = new GameObject("QA native delayed punch receiver", typeof(CapsuleCollider));
            bufferedVictimObject.transform.SetParent(fixture.transform, true);
            bufferedVictimObject.transform.position = motor.transform.position + motor.transform.forward;
            var collider = bufferedVictimObject.GetComponent<CapsuleCollider>();
            collider.height = 1.8f; collider.radius = .25f; collider.center = Vector3.up * .9f;
            bufferedVictim = bufferedVictimObject.AddComponent<AarisOfflineHealth>();
            bufferedVictim.Damaged += BufferedVictimDamaged;
            Physics.SyncTransforms();
            bufferedVictimHealth = bufferedVictim.CurrentHealth;
            int before = battle.AttackSequence;
            battle.SetFireHeld(true); battle.SetFireHeld(false);
            bufferedContactAt = (float)Read(battle, "punchContactTime");
            Require(bufferedContactAt > Time.time && battle.AttackSequence == before + 1,
                "REAL_UNARMED_TRIGGER_DID_NOT_QUEUE_A_PUNCH");
            bufferedWaitUntil = bufferedContactAt + .12f;
            bufferedFrames = 0; bufferedStage = 1;
        }

        private static void BeginBufferedPunchCase()
        {
            ClearBufferedTacticalAim();
            bufferedVictimHealth = bufferedVictim.CurrentHealth;
            bufferedHitsBefore = bufferedVictimHits;
            int before = battle.AttackSequence;
            battle.SetFireHeld(true); battle.SetFireHeld(false);
            bufferedContactAt = (float)Read(battle, "punchContactTime");
            bufferedCombatDeadline = (float)Read(battle, "nextAttack");
            bufferedGunDeadline = (float)Read(bufferedGun, "NextFireTime");
            bufferedSequence = battle.AttackSequence;
            Require(bufferedContactAt > Time.time && bufferedSequence == before + 1,
                "REAL_PUNCH_WINDUP_WAS_NOT_PENDING_BEFORE_TACTICAL_HANDOFF");
            ActivateBufferedTacticalAim(bufferedAction);
            Check(!battle.FireHeld && (float)Read(battle, "punchContactTime") < 0f &&
                (float)Read(battle, "nextAttack") == bufferedCombatDeadline &&
                (float)Read(bufferedGun, "NextFireTime") == bufferedGunDeadline,
                "Tactical aim revokes a real pending punch while retaining action cooldowns",
                BufferedAimName(bufferedAction));
            bufferedWaitUntil = bufferedContactAt + .15f;
            bufferedFrames = 0; bufferedStage = 3;
        }

        private static void BufferedVictimDamaged(AarisOfflineHealth receiver, float amount, GameObject attacker)
        {
            if (attacker == motor.gameObject) bufferedVictimHits++;
            else bufferedVictimForeignHits++;
        }

        private static void VerifyAcceptedWeaponActionAuthority()
        {
            for (int aim = 0; aim < 2; aim++)
            {
                for (int action = 0; action < 3; action++)
                {
                    ClearBufferedTacticalAim();
                    if (inventory.Aiming) inventory.ToggleAim();
                    int magazine = bufferedSemiSpec.magazineSize - (action == 1 ? 1 : 0);
                    bufferedGun.Configure(new AarisWeaponState(bufferedSemiSpec, magazine,
                        bufferedSemiSpec.reserveAmmo, 0f, 0f, false, (uint)(0xB0F00200 + aim * 3 + action)));
                    battle.Equip(bufferedGun);
                    int grenades = (int)Read(tactical, "fragGrenades"), walls = gloo.Count;
                    ActivateBufferedTacticalAim(aim);
                    if (aim == 1) { trajectory.RefreshPreview(); Require(trajectory.Visible, "GRENADE_PREVIEW_NOT_VISIBLE_BEFORE_WEAPON_ACTION"); }
                    if (action == 2)
                    {
                        Check(!inventory.Reload() && (aim == 0 ? gloo.Aiming : tactical.GrenadeAiming && trajectory.Visible) &&
                            bufferedGun.Magazine == magazine && !bufferedGun.Reloading &&
                            (int)Read(tactical, "fragGrenades") == grenades && gloo.Count == walls,
                            "Rejected full-magazine reload retains the accepted tactical preview", BufferedAimName(aim));
                    }
                    else
                    {
                        if (action == 0) { inventory.ToggleAim(); Require(inventory.Aiming, "ADS_ACTION_NOT_ACCEPTED"); }
                        else Require(inventory.Reload() && bufferedGun.Reloading, "RELOAD_ACTION_NOT_ACCEPTED");
                        // Send both stale release dispatches after the accepted
                        // weapon action. Neither is permission to spend a supply.
                        Call(tactical, "CommitGrenadeAim");
                        gloo.ReleaseAndDeploy();
                        Check(!tactical.GrenadeAiming && !gloo.Aiming && !trajectory.Visible &&
                            (int)Read(tactical, "fragGrenades") == grenades && gloo.Count == walls &&
                            bufferedGun.Magazine == magazine,
                            "Accepted weapon action revokes tactical previews and stale release authority",
                            BufferedAimName(aim) + "; " + (action == 0 ? "ADS" : "reload"));
                    }
                    ClearBufferedTacticalAim();
                }
            }
            if (inventory.Aiming) inventory.ToggleAim();
        }

        private static void DisposeBufferedVictim()
        {
            if (bufferedVictim != null) bufferedVictim.Damaged -= BufferedVictimDamaged;
            if (bufferedVictimObject != null)
            { bufferedVictimObject.SetActive(false); Object.Destroy(bufferedVictimObject); }
            bufferedVictimObject = null; bufferedVictim = null;
        }

        private static void CleanupBufferedActionCancellation()
        {
            try
            {
                if (bufferedSavedWeapon != null && bufferedGun != null && inventory != null && battle != null)
                {
                    ClearBufferedTacticalAim();
                    battle.InterruptForTacticalAction();
                    if (inventory.Aiming) inventory.ToggleAim();
                    if (inventory.FistMode) Require(inventory.ToggleFists(), "BUFFERED_FIXTURE_FIST_MODE_RESTORE_FAILED");
                    bufferedGun.Configure(bufferedSavedWeapon);
                    battle.Equip(bufferedGun);
                    // Restore the pre-fixture combat deadline, not a shortened
                    // deadline. The real accepted punch sequence remains counted.
                    Set(battle, "nextAttack", bufferedSavedCombatDeadline);
                    bufferedSavedWeapon = null; bufferedGun = null; bufferedSemiSpec = null;
                }
            }
            finally { DisposeBufferedVictim(); }
        }
    }
}
#endif
