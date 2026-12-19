using UnityEngine;

namespace Aaris.MapReview
{
    // The priority hint is about scheduling. It is never permission to see
    // or damage the player. Only the two selected physical actors can engage.
    public sealed partial class AarisOfflineBRDirector
    {
        private AarisOfflineRival preferredRival;
        private float preferUntil, confirmedUntil, nextPriorityProbe, nextRivalWall;
        private AarisOfflineGlooWall coverService;
        private AarisWeaponInventory encounterInventory;
        private AarisOfflineTacticalHUD encounterHud;

        internal bool HasPriority(AarisOfflineRival rival, float now) =>
            ReferenceEquals(rival, now < preferUntil ? preferredRival : attackerOne);

        internal void Prioritize(AarisOfflineRival rival, bool confirmed)
        {
            if (rival == null || !rival.IsAlive || !CanEngage || player == null ||
                (uint)rival.SpatialSlot >= RivalCount || rivals[rival.SpatialSlot] != rival) return;
            float now = Time.time;
            if (!confirmed && now < confirmedUntil) return;
            if ((rivalSpatialPositions[rival.SpatialSlot] - player.position).sqrMagnitude >
                AarisOfflineRival.PlayerThreatBroadphaseRange * AarisOfflineRival.PlayerThreatBroadphaseRange) return;
            if (preferredRival != rival || now >= preferUntil)
            {
                preferredRival = rival;
                nextPriorityProbe = now;
                rival.RecheckPlayerSoon(now);
            }
            if (confirmed) confirmedUntil = now + .36f;
            preferUntil = now + (confirmed ? 1.25f : .32f);
        }

        private void RefreshPriority(float now)
        {
            if (preferredRival == null || !preferredRival.IsAlive || now >= preferUntil)
            {
                preferredRival = null;
                confirmedUntil = preferUntil = 0f;
                return;
            }
            // One bounded probe outside the normal roster scan. A player
            // looking at an unaware actor cannot give it rear vision.
            if (preferredRival == attackerOne || now < nextPriorityProbe) return;
            nextPriorityProbe = now + .1f;
            if (!preferredRival.HasPlayerSightForSelection()) return;
            if (attackerOne != null && attackerOne.IsAlive) attackerTwo = attackerOne;
            else if (attackerTwo == preferredRival) attackerTwo = null;
            attackerOne = preferredRival;
            attackerOne.RecheckPlayerSoon(now);
        }

        // Only inspect actions visible to an engaged opponent. Never read
        // the human's HP, ammo reserve or position through cover.
        internal bool VisibleRecovery =>
            (encounterHud != null && encounterHud.UsingMedkit) ||
            (encounterInventory != null && encounterInventory.Current != null &&
             encounterInventory.Current.Reloading);

        internal void PrepareRivalWall(AarisOfflineRival bot, float deadline)
        {
            if (!CanEngage || !HasPriority(bot, Time.time) || deadline < nextRivalWall) return;
            if (coverService == null) coverService = player.GetComponent<AarisOfflineGlooWall>();
            if (coverService != null) coverService.RequestRivalCover(deadline);
        }

        internal bool CanPlaceRivalWallAt(float deadline) => deadline >= nextRivalWall;

        internal static float RivalWallDepth(bool closer) => closer ? 1.90f : 2.55f;

        internal bool TryRivalWall(AarisOfflineRival bot, Vector3 feet, Vector3 heading, float now,
            bool closer)
        {
            if (!HasPriority(bot, now) || now < nextRivalWall || !CanEngage) return false;
            if (coverService == null) coverService = player.GetComponent<AarisOfflineGlooWall>();
            if (coverService == null) return false;
            var rotation = Quaternion.LookRotation(heading, Vector3.up);
            var point = feet + heading * RivalWallDepth(closer);
            if (nearbyColliders != null && nearbyColliders.HasPotentialInactiveObstacle(
                point + rotation * AarisGlooWallVisuals.CoverCenter,
                AarisGlooWallVisuals.CoverSize * .5f, rotation)) return false;
            if (!coverService.TryDeployRivalCover(feet, point, rotation)) return false;
            nextRivalWall = now + 3.5f;
            return true;
        }
    }

    internal sealed partial class AarisOfflineRival
    {
        private Vector3 strikeVelocity, dodgeDirection;
        private float strikeUntil, strikeRemaining, dodgeUntil, nextDodgeCheck;
        private AarisVehicleSession observedDriver;

        internal void ReceiveVehicleStrike(Vector3 velocity, float speed)
        {
            velocity.y = 0f;
            if (velocity.sqrMagnitude < .01f) return;
            float severity = Mathf.InverseLerp(3f, 15f, speed);
            strikeVelocity = velocity.normalized * Mathf.Lerp(4f, 14f, severity);
            strikeRemaining = .42f;
            strikeUntil = Time.time + strikeRemaining;
            nextAttack = Mathf.Max(nextAttack, strikeUntil);
            dodgeUntil = 0f;
            horizontalVelocity = Vector3.zero;
            if (groundWindowVaultActive) AbortGroundWindowArc();
        }

        // Integrate a linear slowdown exactly, including the last partial
        // frame. The ordinary capsule Move and cover checks resolve the step.
        private Vector3 StrikeTravel(float dt)
        {
            float start = strikeRemaining;
            float end = strikeRemaining = Mathf.Max(0f, start - dt);
            return strikeVelocity * ((start * start - end * end) / .84f);
        }

        private bool EvadeVehicle(float now, Vector3 feet, float rangeSquared)
        {
            if (now < dodgeUntil) return true;
            if (rangeSquared > 25f * 25f || now < nextDodgeCheck || playerTarget == null ||
                playerTarget.parent == null) return false;
            nextDodgeCheck = now + .14f;
            if (observedDriver == null) observedDriver = playerTarget.GetComponent<AarisVehicleSession>();
            var car = observedDriver != null ? observedDriver.DrivenCar : null;
            if (car == null) return false;
            Vector3 travel = car.DrivingVelocityWorld;
            Vector3 relative = feet - car.transform.position;
            travel.y = 0f;
            if (Mathf.Abs(relative.y) > 2.5f || travel.sqrMagnitude < 36f) return false;
            relative.y = 0f;
            float time = Vector3.Dot(relative, travel) / travel.sqrMagnitude;
            if (time < .22f || time > 1.05f || Vector3.Dot(transform.forward, relative) >= 0f)
                return false;
            Vector3 side = Vector3.Cross(Vector3.up, travel.normalized);
            float lateral = Vector3.Dot(side, relative);
            if (Mathf.Abs(lateral) > 1.65f) return false;
            // A wall or another actor between the bot and the vehicle blocks
            // recognition. No extra scene query for distant or parked cars.
            Vector3 eyes = feet + Vector3.up * 1.25f;
            if (!Physics.Linecast(eyes, car.ChassisCenter,
                out RaycastHit hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                hit.collider.GetComponentInParent<AarisVehicleMotor>() != car) return false;
            dodgeDirection = side * (Mathf.Abs(lateral) < .08f ? avoidanceHandedness : Mathf.Sign(lateral));
            // Check the exit only after confirming a visible collision course.
            // Prefer the short way out, but do not step off a roof or into cover.
            if (!CanDodge(feet, dodgeDirection))
            {
                if (Mathf.Abs(lateral) > .45f || !CanDodge(feet, -dodgeDirection)) return false;
                dodgeDirection = -dodgeDirection;
            }
            dodgeUntil = now + .48f;
            nextDodgeCheck = now + 1.6f;
            nextAttack = Mathf.Max(nextAttack, dodgeUntil);
            return true;
        }

        private bool CanDodge(Vector3 feet, Vector3 side)
        {
            // A chest-height ray can miss a barrier at the knees or head.
            // Check both steps of the dodge before committing to a side.
            Vector3 stride = side * .9f;
            return ClearRetreatStep(feet, feet + stride, out Vector3 first) &&
                ClearRetreatStep(first, first + stride, out _);
        }

        // Probe only when a close, visible threat triggers a retreat. The
        // controller still resolves the real movement and any later changes.
        // Check the intermediate landing separately so a cliff or balcony
        // gap cannot be mistaken for a clear sprint to a distant floor.
        private bool ClearRetreatStep(Vector3 from, Vector3 candidate, out Vector3 to)
        {
            if (!TryGroundedCoverPoint(candidate, out to)) return false;
            Vector3 step = to - from;
            if (owner != null && owner.WouldCrossInactiveCover(from, step, includeActive: true))
                return false;
            return !Physics.CapsuleCast(from + Vector3.up * .46f, from + Vector3.up * 1.45f,
                .29f, step.normalized, step.magnitude, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
        }

        private float RetreatDuration(Vector3 from, Vector3 heading)
        {
            if (!ClearRetreatStep(from, from + heading * 2.35f, out Vector3 first)) return 0f;
            return ClearRetreatStep(first, first + heading * 2.8f, out _) ? 1.35f : .58f;
        }

        internal enum Approach { Push, Patient, Balanced, Cautious }

        // 37 is coprime to 100. Styles are interleaved along the plane route,
        // with the same proportions even when the landing order changes.
        internal static Approach StyleFor(int slot)
        {
            int roll = slot * 37 % 100;
            return roll < 15 ? Approach.Push : roll < 40 ? Approach.Patient :
                roll < 80 ? Approach.Balanced : Approach.Cautious;
        }

        private Approach approach;
        private int remainingWalls, roundsOnTarget;
        private float deployAfter, peekAfter, peekingUntil, swingSign, nextExposureProbe;
        private bool exposedInCover, retryCloser;
        private float nextShelterAttempt;
        private Vector3 incomingDirection;

        private Vector3 lastSightFeet, lastSightPlayer;
        private float nextTrackingProbe, lastConfirmedSightAt = -1f;
        private ContactSearch contactSearch;
        private CombatStep combatStep;

        // Hold a side through short aim pauses. Vary the commitment without
        // drawing from the RNG that controls bursts, spread and remote damage.
        private struct CombatStep
        {
            private float side, changeAt, reverseAfter, reversedAt;
            private int rhythm, bursts;
            private float shiftUntil, pinnedUntil;

            internal bool AfterBurst(float now, float pause, int slot, bool aggressive)
            {
                // Do not spend combat RNG or synchronize every weapon at a
                // shared interval. Leave time to brake before the next shot.
                int beat = (slot + ++bursts * 3) & 3;
                if (Pinned(now) || pause < .5f || beat == 0 || (!aggressive && beat == 2)) return false;
                shiftUntil = now + System.Math.Min(pause - .20f, .32f + .07f * beat);
                return true;
            }

            internal bool Shifting(float now, bool free)
            {
                if (!free) shiftUntil = 0f;
                return now < shiftUntil;
            }

            internal float Choose(float now, int slot, float preferredSide)
            {
                if (side == 0f || now >= changeAt)
                {
                    side = side == 0f ? preferredSide : -side;
                    rhythm = (rhythm + 5) & 7;
                    changeAt = now + 1.2f + ((slot + rhythm) & 7) * .19f;
                }
                return side;
            }

            internal bool Pinned(float now) => now < pinnedUntil;

            internal void Blocked(float now)
            {
                if (side == 0f || Pinned(now)) return;
                if (now < reverseAfter)
                {
                    // Both exits have just failed. Stop pushing the same
                    // corner and let the usual aim and reload rules take over.
                    // Two collision reports from one Move count only once.
                    if (now > reversedAt)
                    {
                        shiftUntil = 0f;
                        reverseAfter = pinnedUntil = now + .48f;
                    }
                    return;
                }
                side = -side;
                changeAt = now + 1.4f;
                reversedAt = now;
                reverseAfter = now + .55f;
            }
        }

        // Anchor the sweep to a remembered bearing. Reusing the live heading
        // as the next bearing would make a stationary bot spin.
        private struct ContactSearch
        {
            private Vector3 bearing, origin, lastSound, soundTravel;
            private float side, startedAt, heardAt, travelAt, lateralHold;
            private bool blocked, heard, checkingOtherSide, bothBlocked;

            // A player crossing the line of sight is already closing one
            // lane. Cut to the other side while the sighting is fresh.
            internal float RetreatSide(float fallback) => lateralHold > 0f && side != 0f ? -side : fallback;

            internal void Observe(Vector3 feet, Vector3 current, Vector3 previous, float seconds)
            {
                bearing = default;
                origin = current;
                soundTravel = default;
                heardAt = 0f;
                heard = false;
                blocked = checkingOtherSide = bothBlocked = false;
                if (seconds <= 0f || seconds > .4f)
                {
                    side = lateralHold = 0f;
                    return;
                }
                // Guess the exit side from two actual sightings. Ignore
                // sub-step jitter, vertical motion and discontinuities.
                Vector3 travel = current - previous;
                travel.y = 0f;
                float reach = .25f + seconds * 8.5f;
                if (travel.sqrMagnitude > reach * reach) { side = lateralHold = 0f; return; }
                Vector3 across = Vector3.Cross(Vector3.up, current - feet);
                float lateral = Vector3.Dot(travel, across);
                if (lateral * lateral > .04f * .04f * across.sqrMagnitude)
                {
                    side = lateral > 0f ? 1f : -1f;
                    lateralHold = .28f;
                }
                // A single small step between two sightings is noise. A
                // sustained stop cancels the old prediction of an exit side.
                else if ((lateralHold -= seconds) <= 0f) side = lateralHold = 0f;
            }

            private void RememberSound(Vector3 sound, float now)
            {
                lastSound = sound;
                heardAt = now;
                heard = true;
            }

            internal void Hear(Vector3 sound, bool continuing, float now)
            {
                // Keep the scan anchored to the doorway, but measure travel
                // between consecutive sounds. A pause followed by two fresh
                // footsteps can still give away which exit the player took.
                Vector3 offset = sound - origin;
                offset.y = 0f;
                if (continuing && offset.sqrMagnitude <= 1.5f * 1.5f)
                {
                    RememberSound(sound, now);
                    return;
                }
                float elapsed = now - heardAt;
                bool recent = continuing && heard && elapsed > 0f && elapsed <= .7f;
                Vector3 trail = sound - lastSound;
                this = default;
                origin = sound;
                RememberSound(sound, now);
                // Test speed in 3D. A stationary follow-up must not extend
                // the lifetime of an earlier directional hint.
                float reach = .25f + 7f * elapsed;
                if (recent && trail.sqrMagnitude <= reach * reach)
                {
                    trail.y = 0f;
                    soundTravel = trail;
                    travelAt = now;
                }
            }

            internal bool AtContact(float distance) =>
                distance <= 2f || (bearing.sqrMagnitude > .01f && distance <= 2.8f);

            private float HeardSide(float now, Vector3 toward)
            {
                if (now - travelAt > 1.4f) return 0f;
                float cross = Vector3.Dot(Vector3.Cross(Vector3.up, toward), soundTravel);
                return cross * cross > .25f ? (cross > 0f ? 1f : -1f) : 0f;
            }

            // Look a little past the last observed corner on approach. The
            // travel goal stays at the observation. This changes only facing,
            // never permission to acquire, fire, or see through a wall.
            internal Vector3 WatchExit(float now, float sinceSight, Vector3 toward, float distance, int slot)
            {
                if (distance >= 12f || distance <= 2f || bearing.sqrMagnitude > .01f) return toward;
                float sign = sinceSight >= 0f && sinceSight <= 1.4f && lateralHold > 0f ? side : 0f;
                if (sign == 0f) sign = HeardSide(now, toward);
                if (sign == 0f) return toward;
                float influence = Mathf.Clamp((12f - distance) * .15f, 0f, 1f) *
                    Mathf.Clamp((distance - 2f) * .65f, 0f, 1f);
                return toward + Vector3.Cross(Vector3.up, toward) *
                    (sign * influence * (.32f + (slot & 3) * .06f));
            }

            // Ease into the last two metres before inspecting a doorway. A
            // rusher still closes faster than a cautious or patient rival.
            internal static float ApproachSpeed(float speed, float distance, bool push, bool careful)
            {
                float fraction = push ? .74f : careful ? .38f : .54f;
                float blend = Mathf.Clamp((distance - 2f) / 4f, 0f, 1f);
                return speed * (fraction + (1f - fraction) * blend);
            }

            // Take one short step to see around the likely exit. Its direction
            // comes only from the last observations, never a hidden Transform.
            // The normal motor, collision slide and firing checks still apply.
            internal Vector3 CheckSide(float now, int slot, bool cautious)
            {
                float age = now - startedAt;
                float delay = (cautious ? .42f : .22f) + (slot & 3) * .04f;
                if (blocked)
                {
                    // Wait for the second look before trying the other edge.
                    // A second collision ends footwork for this contact.
                    float retry = 1.08f + delay * .5f;
                    if (bothBlocked || age < retry || age >= retry + .38f) return Vector3.zero;
                    checkingOtherSide = true;
                    return Vector3.Cross(Vector3.up, bearing) * (-side * (cautious ? .70f : .95f));
                }
                if (age < delay || age >= .88f) return Vector3.zero;
                return Vector3.Cross(Vector3.up, bearing) * (side * (cautious ? .75f : 1.05f));
            }

            internal void BlockStep()
            {
                blocked = true;
                if (checkingOtherSide) bothBlocked = true;
            }

            internal Vector3 Look(float now, Vector3 toward, float preferredSide)
            {
                if (bearing.sqrMagnitude < .01f)
                {
                    bearing = toward;
                    startedAt = now;
                    if (side == 0f)
                    {
                        side = HeardSide(now, bearing);
                        if (side == 0f) side = preferredSide;
                    }
                }
                // Inspect the likely exit, then check the opposite side.
                // TurnTowardsTravel still owns the angular speed.
                float age = now - startedAt;
                // A continuing sound can outlive one sweep. Recheck the
                // bearing without restarting the one-shot sidestep.
                if (age >= 4.5f) age %= 4.5f;
                float offset = age < .18f ? 0f : age < .94f ? 1.25f :
                    age < 1.95f ? -1.25f : age < 2.8f ? 0f : age < 3.7f ? .9f : -.9f;
                return bearing + Vector3.Cross(Vector3.up, bearing) * (side * offset);
            }
        }

        private void RememberSight(float now, Vector3 feet, Vector3 human)
        {
            contactSearch.Observe(feet, human, lastSightPlayer, now - lastConfirmedSightAt);
            lastConfirmedSightAt = now;
            lastSightFeet = feet;
            lastSightPlayer = human;
            nextTrackingProbe = now + (owner.HasPriority(this, now) ? .065f : .115f);
        }

        private bool InReachAndView(Vector3 feet, Vector3 human)
        {
            float reach = carriedGun == null || (carriedMagazine <= 0 && carriedReserve <= 0)
                ? UnarmedPlayerInterestRadius : SightRange;
            var stance = playerActions != null ? playerActions.MovementStance :
                AarisBattleActions.PlayerStance.Standing;
            return InPlayerView(transform.forward, human - feet, reach, stance);
        }

        // Decimate only the two physics rays used for tracking. Never reuse
        // a tracking result for acquiring a target or resolving a shot.
        private bool MaintainPlayerSight(float now, Vector3 feet, Vector3 human)
        {
            if (!InReachAndView(feet, human)) return false;
            if (now < nextTrackingProbe && (feet - lastSightFeet).sqrMagnitude < .25f &&
                (human - lastSightPlayer).sqrMagnitude < .25f) return true;
            if (!HasSightTo(playerTarget)) return false;
            RememberSight(now, feet, human);
            return true;
        }

        private void NotePlayerHit(Vector3 origin, float now)
        {
            owner.Prioritize(this, true);
            ConsiderShelter(origin, now, false);
        }

        // A fighter that spent the last round in a visible exchange can
        // protect a reload even if the player has not landed a hit yet.
        private void ConsiderShelter(Vector3 origin, float now, bool emptyMagazine)
        {
            if (virtualBody || remainingWalls <= 0 || deployAfter > 0f || now < nextShelterAttempt ||
                groundWindowVaultActive || peekAfter > 0f || now < peekingUntil) return;
            // A low magazine makes shelter useful earlier. A hit during a
            // reload can still provoke a wall, but never shortens the reload.
            bool vulnerable = now < reloadUntil || (carriedGun != null && carriedMagazine <= 3);
            if (emptyMagazine && (carriedReserve <= 0 || now < coverUntil ||
                !owner.HasPriority(this, now))) return;
            float threshold = approach == Approach.Cautious ? .90f :
                approach == Approach.Push ? .72f : .82f;
            if (!vulnerable && health.CurrentHealth > health.MaximumHealth * threshold) return;
            Vector3 delta = origin - transform.position;
            delta.y = 0f;
            if (delta.sqrMagnitude < 7f * 7f || delta.sqrMagnitude > MaximumFireRange * MaximumFireRange)
                return;
            float delay = approach == Approach.Push ? .18f : approach == Approach.Cautious ? .43f : .27f;
            float deadline = now + delay + NextVirtualRandom() * .09f;
            // Do not suppress the normal cover search while another actor
            // owns the shared deployment cooldown.
            if (!owner.CanPlaceRivalWallAt(deadline)) return;
            retryCloser = false;
            deployAfter = deadline;
            owner.PrepareRivalWall(this, deployAfter);
        }

        private void ReloadBehindWall(float now)
        {
            if (carriedGun == null || carriedReserve <= 0 || now < reloadUntil ||
                carriedMagazine > Mathf.Max(3, carriedGun.magazineSize / 3)) return;
            int refill = Mathf.Min(carriedReserve, carriedGun.magazineSize - carriedMagazine);
            if (refill <= 0) return;
            carriedMagazine += refill;
            carriedReserve -= refill;
            burstRemaining = 0;
            reloadUntil = now + carriedGun.reloadSeconds;
            nextAttack = Mathf.Max(nextAttack, reloadUntil);
        }

        private bool TryPeekEdge(Vector3 position, Vector3 side, out Vector3 edge)
        {
            if (!TryGroundedCoverPoint(position + side, out edge) ||
                owner.WouldCrossInactiveCover(position, edge - position)) return false;
            // Sweep the route as well as checking the destination. The ray
            // toward the remembered threat is for choosing a side only.
            Vector3 step = edge - position;
            if (Physics.CapsuleCast(position + Vector3.up * .48f, position + Vector3.up * 1.46f,
                .28f, step.normalized, step.magnitude, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore)) return false;
            Vector3 eye = edge + Vector3.up * RivalShotHeight;
            Vector3 path = lastKnownPosition + Vector3.up * 1.07f - eye;
            float length = path.magnitude - .6f;
            if (length <= 0f) return false;
            Ray ray = new Ray(eye, path.normalized);
            return !owner.TryRivalCoverDistance(ray, length, out _) &&
                !Physics.Raycast(ray, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        }

        private void RespondToHit(float now, Vector3 position)
        {
            if (deployAfter > 0f && now >= deployAfter)
            {
                float late = now - deployAfter;
                deployAfter = 0f;
                if (late < .35f && owner.HasPriority(this, now) && capsule.isGrounded &&
                    !groundWindowVaultActive && healingUntil <= 0f && HasSightTo(playerTarget))
                {
                    // Both actors may have moved during the reaction delay.
                    Vector3 delta = playerTarget.position - position;
                    delta.y = 0f;
                    if (delta.sqrMagnitude < 49f || delta.sqrMagnitude > MaximumFireRange * MaximumFireRange)
                        return;
                    incomingDirection = delta.normalized;
                    lastKnownPosition = playerTarget.position;
                    if (!owner.TryRivalWall(this, position, incomingDirection, now, retryCloser))
                    {
                        // A slope or prop may obstruct the original footprint.
                        // Try one closer depth on a later frame, with fresh
                        // sight, support, occupancy and priority checks.
                        if (!retryCloser && owner.CanPlaceRivalWallAt(now))
                        {
                            retryCloser = true;
                            deployAfter = now + .12f;
                            return;
                        }
                        nextShelterAttempt = now + 1.5f;
                        // A blocked placement or shared cooldown must not
                        // leave the hit reaction without a cover search.
                        if (now >= nextCoverQuery && owner.TryClaimProactiveCover(now))
                            TrySeekTacticalCover(lastKnownPosition, now);
                        return;
                    }
                    nextTrackingProbe = 0f;
                    ReloadBehindWall(now);
                    remainingWalls--;
                    horizontalVelocity = Vector3.zero;
                    coverDestination = position;
                    bool needsHeal = medkits > 0 && health.CurrentHealth < health.MaximumHealth * .5f;
                    // A medkit cannot start during a reload. Reserve the full
                    // channel after both the reload and quiet period complete.
                    float quietAt = Mathf.Max(reloadUntil, lastThreatAt + HealQuietSeconds);
                    peekAfter = needsHeal ? Mathf.Max(now, quietAt) + MedkitUseSeconds + .5f :
                        Mathf.Max(now + (approach == Approach.Patient ? 2.4f : 1.25f), reloadUntil + .08f);
                    coverUntil = nextCoverQuery = peekAfter;
                    nextExposureProbe = now;
                    physicalThinkPending = alternativePending = false;
                    nextThink = now + .12f;
                    canSee = false;
                    target = null;
                    targetHealth = null;
                    breakawayUntil = escapeUntil = 0f;
                }
            }
            if (peekAfter <= 0f) return;
            // If a flank or a destroyed wall exposes the actor, release the
            // hold on a confirmed sighting. Keep real reload and aim times.
            if (canSee && target == playerTarget && owner.MayAttackPlayer(this) &&
                now >= reloadUntil && healingUntil <= 0f && HasSightTo(playerTarget))
            {
                peekAfter = coverUntil = 0f;
                return;
            }
            if (now < peekAfter) return;
            // A later sound can postpone treatment beyond the original
            // estimate. Keep the edge plan through the real channel. Its
            // final tick runs after this decision, even when due this frame.
            if (!canSee && (healingUntil > 0f || now < reloadUntil))
            {
                peekAfter = Mathf.Max(now, Mathf.Max(healingUntil, reloadUntil)) + .08f;
                coverUntil = peekAfter;
                nextCoverQuery = Mathf.Max(nextCoverQuery, peekAfter);
                return;
            }
            peekAfter = 0f;
            if (canSee) return;
            // Try alternating edges. The normal controller still owns travel,
            // collision, facing and the final line of sight.
            // Up close a 2.95 m sidestep still points through the far
            // corner. Project that corner back onto the movement line.
            // Only use the remembered contact. Both candidate routes must
            // still pass the support, sweep and real sight tests.
            float depth = Vector3.Dot(lastKnownPosition - position, incomingDirection);
            float farFace = AarisOfflineBRDirector.RivalWallDepth(retryCloser) +
                AarisGlooWallVisuals.CoverCenter.z + AarisGlooWallVisuals.CoverSize.z * .5f;
            float halfWidth = AarisGlooWallVisuals.CoverSize.x * .5f + .16f;
            float stride = Mathf.Clamp(halfWidth * depth / Mathf.Max(1f, depth - farFace) + .12f, 2.95f, 4.1f);
            Vector3 side = Vector3.Cross(Vector3.up, incomingDirection) * (swingSign * stride);
            swingSign = -swingSign;
            if (!TryPeekEdge(position, side, out Vector3 edge) &&
                !TryPeekEdge(position, -side, out edge)) return;
            coverDestination = edge;
            peekingUntil = coverUntil = now + 1.05f + (stride - 2.95f) / Mathf.Max(1f, owner.RivalArmedSprintSpeed);
            nextCoverQuery = Mathf.Max(nextCoverQuery, peekingUntil);
            investigateUntil = now + 2.5f;
            nextThink = now;
        }

        private bool UnsafeShelter(float now, bool holding, bool seeking, bool exposed)
        {
            if (!holding || seeking || exposed || medkits <= 0 ||
                health.CurrentHealth >= health.MaximumHealth * .5f)
            {
                nextExposureProbe = 0f;
                return exposed;
            }
            // Investigation memory lasts longer than the quiet interval.
            // A sheltered actor can treat injuries while remembering the
            // threat. A flanking player interrupts even outside the view cone.
            if (now >= nextExposureProbe)
            {
                nextExposureProbe = now + .18f;
                exposedInCover = (playerTarget.position - transform.position).sqrMagnitude <
                    MaximumSightRange * MaximumSightRange && HasSightTo(playerTarget);
            }
            return exposedInCover;
        }
    }
}
