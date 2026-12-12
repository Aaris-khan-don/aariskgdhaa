#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisTacticalSystemsAcceptanceQA
    {
        private const int SyntheticSoundSource = -2000000000;
        private static readonly float[] rivalAttackDeadlines = new float[100];
        private static readonly float[] rivalSupplyDeadlines = new float[100];
        private static void GroundFeatures()
        {
            if (Time.time - phaseStarted < .35f || !AarisTacticalAwareness.IsVisible ||
                !(bool)Read(director, "zonePlanReady")) return;
            VerifyZoneDamageAtVisibleBoundary();
            VerifyZoneLineAtTerrainSeam();
            AarisTacticalAwareness.ResetForNewMatch();
            Vector3 here = motor.transform.position;
            Check(!AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep, here + Vector3.right * 3f, -100, true) &&
                !AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire, here + Vector3.right * 3f, motor.gameObject.GetInstanceID()),
                "Own footsteps and gunfire do not reveal a false enemy cue");
            Check(!AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep, here + Vector3.right * 36f, -101) &&
                !AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire, here + Vector3.right * 181f, -102) &&
                !AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Vehicle, here + Vector3.right * 91f, -103) &&
                !AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire, new Vector3(float.NaN, 0f, 0f), -104),
                "Range-limited and finite sound sources only");
            Check(AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep, here + Vector3.right * 10f, -200) &&
                AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Footstep, here + Vector3.forward * 10f, -200) &&
                AarisTacticalAwareness.LiveSoundCount == 1, "Repeated source refreshes one cue");
            for (int i = 0; i < 40; i++)
                AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Vehicle,
                    here + Vector3.forward * 85f, SyntheticSoundSource - i);
            var ring = (AarisTacticalSoundEvent[])Read(Read(awareness, "sounds"), "entries");
            Check(Array.Exists(ring, entry => entry.SourceId == -200),
                "A nearby footstep survives a burst of distant moving vehicles");
            AarisTacticalAwareness.ResetForNewMatch();
            for (int i = 0; i < 40; i++)
                Require(AarisTacticalAwareness.PublishSound((AarisTacticalSoundKind)(i % 3),
                    here + new Vector3(i % 7 - 3f, 0f, 8f), SyntheticSoundSource - i), "AUDIBLE_EVENT_REJECTED");
            Check(AarisTacticalAwareness.LiveSoundCount == 24, "Sound ring stays bounded after forty distinct events");
            if (!PresentationOnly)
            {
                for (int i = 0; i < 128; i++)
                    AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire, here + Vector3.forward * 20f, SyntheticSoundSource - 1000 - i);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 10000; i++)
                    AarisTacticalAwareness.PublishSound(AarisTacticalSoundKind.Gunfire, here + Vector3.forward * 20f, SyntheticSoundSource - 2000 - i);
                report.soundPublishGcTotalBytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(report.soundPublishGcTotalBytes == 0, "Warmed production sound publication allocates zero managed bytes",
                    "10000 calls; caller and report formatting are outside the measured interval");
            }
            damageActor = new GameObject("QA actual damage attacker");
            damageActor.transform.position = here + Vector3.right * 10f;
            health.DamageReceived += ObserveNotice;
            noticesBound = true;
            health.ApplyHitDamage(4f, damageActor, false);
            Check(noticeCount == 1 && lastNotice.Kind == AarisDamageKind.Bullet && lastNotice.HasDirection &&
                lastNotice.Origin == damageActor.transform.position && AarisTacticalAwareness.ActiveDamageArcs > 0,
                "Accepted bullet HP loss publishes its real incoming origin");
            Vector3 blast = here + Vector3.left * 7f;
            health.ApplyExplosionDamage(4f, damageActor, blast);
            Check(lastNotice.Kind == AarisDamageKind.Explosion && lastNotice.HasDirection && lastNotice.Origin == blast,
                "Explosion bearing uses blast origin rather than thrower position");
            health.ApplyDamage(1f, null);
            Check(lastNotice.Kind == AarisDamageKind.Zone && !lastNotice.HasDirection &&
                AarisTacticalAwareness.ActiveDamageArcs >= 3,
                "Zone damage uses an environmental ring without a false shooter direction");
            AarisTacticalAwareness.PublishSafeZone(here + Vector3.forward * 300f, 220f);
            health.ApplyDamage(1f, null);
            Vector3 headingVector = motor.AimCamera.transform.forward;
            float markerBearing = Mathf.Atan2(headingVector.x, headingVector.z) - 70f * Mathf.Deg2Rad;
            AarisTacticalAwareness.PublishAirdrop(here +
                new Vector3(Mathf.Sin(markerBearing), 0f, Mathf.Cos(markerBearing)) * 150f, true);
            phaseStarted = Time.time;
            initialFrame = Time.frameCount;
            phase = 5;
        }

        private static void VerifyZoneDamageAtVisibleBoundary()
        {
            var originalCenter = (Vector2)Read(director, "center");
            var originalRadius = (float)Read(director, "radius");
            var originalStart = (float)Read(director, "startedAt");
            var originalSpawnComplete = (bool)Read(director, "spawnComplete");
            Vector3 feet = motor.transform.position;
            float before = health.CurrentHealth;
            const float radius = 65f;
            try
            {
                Set(director, "radius", radius);
                Set(director, "spawnComplete", false);
                float firstClose = ((float[])Read(director, "CloseStarts"))[0];
                Set(director, "startedAt", Time.time - firstClose - 1f);
                Set(director, "center", new Vector2(feet.x - radius + 1f, feet.z));
                Check(!(bool)Call(director, "Outside", feet),
                    "The visible metre inside the blue ring is safe");
                Call(director, "ApplyZoneDamage");
                Check(health.CurrentHealth == before, "Inside the blue ring no zone damage is applied");
                Set(director, "center", new Vector2(feet.x - radius - 1f, feet.z));
                Call(director, "ApplyZoneDamage");
                Check(health.CurrentHealth < before,
                    "A closing zone damages exposed players during pending rival spawns");
            }
            finally
            {
                Set(director, "center", originalCenter);
                Set(director, "radius", originalRadius);
                Set(director, "startedAt", originalStart);
                Set(director, "spawnComplete", originalSpawnComplete);
                health.RestoreHealth(before - health.CurrentHealth);
            }
        }

        private static void VerifyZoneLineAtTerrainSeam()
        {
            foreach (var tile in (Terrain[])Read(director, "terrains"))
            {
                var origin = tile.transform.position;
                var size = tile.terrainData.size;
                if (origin.x != 0f) continue;
                for (int i = 1; i < 8; i++)
                {
                    float z = origin.z + size.z * (i / 8f);
                    var point = new Vector3(0f, 0f, z);
                    float ground = origin.y + tile.SampleHeight(point);
                    if (ground <= -32f) continue;
                    object[] support = { 0f, z, 0f, 2f };
                    Check(!(bool)Call(director, "TryGetGround", support) &&
                        Mathf.Abs((float)Call(director, "BoundaryHeightAt", 0f, z) - ground) < .1f,
                        "The zone line follows real terrain across a seam where bot spawn probes reject it");
                    return;
                }
            }
            Require(false, "ZONE_LINE_TEST_NEEDS_DRY_NATIVE_SEAM");
        }

        private static void ExpireSounds()
        {
            if (Time.frameCount <= initialFrame + 2 || Time.time - phaseStarted < .15f) return;
            if (initialFrame >= 0)
            {
                // The graphics fixture publishes fresh inputs after its
                // rendering gates are ready, and inspects that exact frame.
                if (!PresentationOnly) CheckGameplayDamageBearings();
                initialFrame = -1;
                VerifyCompassClearance();
                RequestScreenshot("tactical-sound-and-damage-hud");
                return;
            }
            if (Time.time - phaseStarted < 1.6f) return;
            var queue = Read(awareness, "sounds");
            var entries = (AarisTacticalSoundEvent[])Read(queue, "entries");
            bool stale = false;
            for (int i = 0; i < entries.Length; i++)
                if (entries[i].SourceId <= SyntheticSoundSource && entries[i].SourceId >= SyntheticSoundSource - 12000 &&
                    entries[i].ExpiresAt != 0f) stale = true;
            Check(!stale, "Heard-source memory expires through normal HUD updates");
            AarisTacticalAwareness.ResetForNewMatch();
            Check(AarisTacticalAwareness.LiveSoundCount == 0 && AarisTacticalAwareness.ActiveDamageArcs == 0 &&
                AarisTacticalAwareness.VisibleSoundCount == 0, "Explicit awareness reset clears queue, arcs and pooled glyphs");
            health.RestoreHealth(health.MaximumHealth);
            if (PresentationOnly) { BeginPresentationSupply(); return; }
            phaseStarted = Time.time;
            phase = 6;
        }

        private static void CheckGameplayDamageBearings()
        {
            Check(AarisTacticalAwareness.VisibleSoundCount > 0 && AarisTacticalAwareness.VisibleSoundCount <= 6,
                "Audible cues appear through the actual 12Hz pooled HUD");
            var arcs = (Array)Read(awareness, "damageArcs");
            var arc = (MaskableGraphic)arcs.GetValue(0);
            Vector3 direction = damageActor.transform.position - motor.transform.position;
            float sourceBearing = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            Vector3 view = motor.AimCamera.transform.forward;
            float heading = Mathf.Atan2(view.x, view.z) * Mathf.Rad2Deg;
            float expectedZ = -Mathf.DeltaAngle(heading, sourceBearing);
            Check(arc.gameObject.activeInHierarchy &&
                Mathf.Abs(Mathf.DeltaAngle(expectedZ, arc.rectTransform.localEulerAngles.z)) < 2f,
                "Damage arc renders the camera-relative incoming bearing");
            var boundaryArc = (MaskableGraphic)Read(awareness, "zoneBoundaryDamage");
            var zonePosition = (Vector3)Read(awareness, "zoneDamageCenter");
            Vector3 safeSide = zonePosition - motor.transform.position;
            float safeBearing = Mathf.Atan2(safeSide.x, safeSide.z) * Mathf.Rad2Deg;
            float expectedBoundary = 180f - Mathf.DeltaAngle(heading, safeBearing);
            float actualBoundary = boundaryArc.rectTransform.localEulerAngles.z;
            float remaining = (float)Read(awareness, "zoneDamageUntil") - Time.time;
            Check(boundaryArc.gameObject.activeInHierarchy &&
                Vector3.Dot(safeSide, Vector3.forward) > 290f &&
                Mathf.Abs(Mathf.DeltaAngle(expectedBoundary, actualBoundary)) < 2f,
                "Actual zone HP loss places a red arc on the unsafe side",
                $"active={boundaryArc.gameObject.activeInHierarchy}, expected={expectedBoundary:F1}, " +
                $"observed={actualBoundary:F1}, remaining={remaining:F3}, safe offset={safeSide}");
            Check(((Image)Read(awareness, "zoneMarker")).gameObject.activeInHierarchy &&
                ((Image)Read(awareness, "airdropMarker")).gameObject.activeInHierarchy,
                "Safe zone and supply markers appear on the compass");
        }

        private static void AwaitPopulation()
        {
            rivals = (Array)Read(director, "rivals");
            int spawned = (int)Read(director, "spawnedRivals");
            if (spawned != lastSpawned)
            {
                for (int i = 0; i < rivals.Length; i++)
                {
                    var actor = rivals.GetValue(i) as Component;
                    if (actor == null || seenRivals[i] != null) continue;
                    seenRivals[i] = actor;
                    Vector3 away = actor.transform.position - motor.transform.position;
                    Check(away.sqrMagnitude >= 59.5f * 59.5f,
                        "Observed new rival outside the 60m exclusion", "slot=" + i);
                }
                lastSpawned = spawned;
            }
            if (!(bool)Read(director, "spawnComplete") || !supply.Prepared)
            {
                Require(Time.time - phaseStarted < 100f, "100_RIVAL_OR_SUPPLY_PREWARM_TIMEOUT");
                return;
            }
            Check(spawned == 100, "All 100 authored rival slots populated in the native world");
            report.spawnedRivals = spawned;
            Vector3[] positions = new Vector3[rivals.Length];
            for (int i = 0; i < rivals.Length; i++)
            {
                var actor = rivals.GetValue(i) as Component;
                positions[i] = actor != null ? actor.transform.position : Vector3.zero;
                rivalOrigins[i] = positions[i];
                rivalHealth[i] = actor != null ? actor.GetComponent<AarisOfflineHealth>() : null;
            }
            Set(director, "nextMatchPacingAt", 0f);
            int ticks = director.PacingTickCount;
            director.TickMatchPacing(Time.time);
            director.TickMatchPacing(Time.time);
            Check(director.PacingTickCount == ticks + 1 && director.LastPacingCandidateCount <= 8,
                "Director cadence admits one bounded turn and rejects same-frame catch-up");
            for (int i = 0; i < rivals.Length; i++)
            {
                var actor = rivals.GetValue(i) as Component;
                Require(actor == null || actor.transform.position == positions[i], "DIRECTOR_TELEPORTED_RIVAL_" + i);
            }
            Check((int)Read(director, "spawnedRivals") == spawned,
                "Pacing updates waypoints without spawning or relocating a rival");
            VerifyMinimapCoordinates();
            VerifyCompoundCrowdCapacity();
            VerifyLootPlan();
            VerifyAuthoredMapPressureAdmission(positions);
            phaseStarted = Time.time;
            phase = 7;
        }

        // A staging lane and an actor's final contact point have separate
        // contracts. A flat 58 m minimum rejects short approaches and admits
        // points the actor cannot reach from its arrival tolerance.
        private static bool InPressureBand(bool approach, float distance, float range, bool armed)
        {
            const float tolerance = .05f;
            if (!approach) return distance >= 80f - tolerance && distance <= 160f + tolerance;
            if (!armed) return Mathf.Abs(distance - 9f) <= tolerance;
            return distance >= 8f && distance <= 64f + tolerance && distance + 3f < range &&
                Mathf.Abs(distance - Mathf.Min(.8f * range, 64f)) <= tolerance;
        }

        private static void VerifyAuthoredMapPressureAdmission(Vector3[] actorPositions)
        {
            Require(InPressureBand(false, 80f, 22f, true) && InPressureBand(false, 160f, 22f, true) &&
                !InPressureBand(false, 79f, 22f, true) && !InPressureBand(false, 161f, 22f, true) &&
                InPressureBand(true, 17.6f, 22f, true) && !InPressureBand(true, 58f, 22f, true) &&
                InPressureBand(true, 64f, 80f, true) && !InPressureBand(true, 9f, 80f, true) &&
                InPressureBand(true, 9f, 2.25f, false) && !InPressureBand(true, 7f, 2.25f, false) &&
                !InPressureBand(true, 58f, 2.25f, false), "PRESSURE_BAND_CONTROL_FAILED");
            // Placement integration only: no actor, camera, circle or order is
            // relocated. Run before the measured warmup, not inside Sample().
            var plan = Object.FindFirstObjectByType<AarisWeaponLootWorld>().CompoundPlan;
            var tiles = (Terrain[])Read(director, "terrains");
            Vector3 savedHeading = (Vector3)Read(director, "pacingTravelDirection");
            float savedSpeed = (float)Read(director, "pacingTravelSpeed");
            int savedCursor = (int)Read(director, "pressureHomeCursor");
            Vector3 playerPosition = motor.transform.position;
            int spawned = (int)Read(director, "spawnedRivals");
            int orders = director.StrategicOrderCount;
            var observers = new Vector3[3];
            observers[0] = playerPosition;
            float safeRadius = Mathf.Max(4f, director.SafeZoneRadius - 30f);
            try
            {
                // Select two separated residential samples by map position,
                // before asking whether any waypoint succeeds. This prevents
                // selecting an observer merely because its route passed.
                for (int sample = 1; sample < observers.Length; sample++)
                {
                    Vector3 aim = director.SafeZoneCenter + Vector3.right *
                        ((sample == 1 ? -1f : 1f) * Mathf.Min(300f, safeRadius * .35f));
                    float best = float.PositiveInfinity;
                    bool found = false;
                    for (int home = 0; home < plan.AuthoredHomeCount; home++)
                    {
                        Vector3 center = plan.GetHome(home).Center;
                        Vector3 inward = director.SafeZoneCenter - center; inward.y = 0f;
                        if (inward.sqrMagnitude < 1f) inward = Vector3.forward;
                        Vector3 candidate = center + inward.normalized * 28f;
                        Vector3 zoneOffset = candidate - director.SafeZoneCenter; zoneOffset.y = 0f;
                        if (zoneOffset.magnitude > safeRadius - 180f) continue;
                        bool separated = true;
                        for (int previous = 0; previous < sample; previous++)
                        {
                            Vector3 delta = candidate - observers[previous]; delta.y = 0f;
                            if (delta.sqrMagnitude < 150f * 150f) separated = false;
                        }
                        Vector3 fromAim = candidate - aim; fromAim.y = 0f;
                        if (!separated || fromAim.sqrMagnitude >= best ||
                            !TryPressureProbeGround(tiles, candidate, out float height)) continue;
                        candidate.y = height + .08f;
                        if (!(bool)Call(director, "SpawnClear", candidate)) continue;
                        best = fromAim.sqrMagnitude;
                        observers[sample] = candidate;
                        found = true;
                    }
                    Require(found, "NO_SEPARATED_AUTHORED_PRESSURE_OBSERVER_" + sample);
                }
                Set(director, "pacingTravelSpeed", 4.2f);
                for (int sample = 0; sample < observers.Length; sample++)
                {
                    Vector3 here = observers[sample];
                    int staging = 0, approach = 0, attempts = 0;
                    for (int bearing = 0; bearing < 4; bearing++)
                    {
                        Set(director, "pacingTravelDirection", Quaternion.Euler(0f, bearing * 90f, 0f) * Vector3.forward);
                        int considered = 0;
                        for (int n = 0; n < rivals.Length && considered < 4; n++)
                        {
                            int slot = (n + bearing * 25) % rivals.Length;
                            if (rivalHealth[slot] == null || rivalHealth[slot].IsDead) continue;
                            Vector3 delta = actorPositions[slot] - here; delta.y = 0f;
                            if (delta.sqrMagnitude < 70f * 70f || delta.sqrMagnitude > 650f * 650f) continue;
                            considered++;
                            for (int stage = 0; stage < 2; stage++)
                            {
                                object[] arguments = { slot, actorPositions[slot], here, stage == 1, Vector3.zero };
                                attempts++;
                                if (!(bool)Call(director, "TryPressureWaypoint", arguments)) continue;
                                Vector3 goal = (Vector3)arguments[4];
                                bool finite = !float.IsNaN(goal.x) && !float.IsInfinity(goal.x) &&
                                    !float.IsNaN(goal.y) && !float.IsInfinity(goal.y) &&
                                    !float.IsNaN(goal.z) && !float.IsInfinity(goal.z);
                                Require(finite, "PRESSURE_GOAL_IS_NOT_FINITE");
                                bool grounded = TryPressureProbeGround(tiles, goal, out float height);
                                Require(grounded, "PRESSURE_GOAL_HAS_NO_SUPPORTED_NATIVE_TERRAIN");
                                Vector3 offset = goal - here; offset.y = 0f;
                                Vector3 zoneOffset = goal - director.SafeZoneCenter; zoneOffset.y = 0f;
                                object rival = rivals.GetValue(slot);
                                float range = (float)Read(rival, "FireRange");
                                bool armed = Read(rival, "carriedGun") != null;
                                Require(Mathf.Abs(goal.y - height - .08f) < .035f &&
                                    zoneOffset.magnitude <= safeRadius + .05f &&
                                    InPressureBand(stage == 1, offset.magnitude, range, armed) &&
                                    Mathf.Abs(goal.x) <= 950.05f && Mathf.Abs(goal.z) <= 950.05f,
                                    "PRESSURE_GOAL_VIOLATES_NATIVE_HEIGHT_CIRCLE_OR_PLAYER_BAND slot=" +
                                    slot + " stage=" + stage + " distance=" + offset.magnitude + " range=" + range);
                                if (stage == 0) staging++; else approach++;
                            }
                        }
                    }
                    Check(staging > 0 && approach > 0 && attempts <= 32,
                        "Actual-map staging and approach admission at observer " + sample,
                        "observer=" + here + "; calls=" + attempts + "; staging=" + staging +
                        "; approach=" + approach + "; four headings, actual live rival feet; placement only");
                }
            }
            finally
            {
                Set(director, "pacingTravelDirection", savedHeading);
                Set(director, "pacingTravelSpeed", savedSpeed);
                Set(director, "pressureHomeCursor", savedCursor);
            }
            for (int i = 0; i < rivals.Length; i++)
            {
                var actor = rivals.GetValue(i) as Component;
                Require(actor == null || actor.transform.position == actorPositions[i], "PRESSURE_PROBE_MOVED_RIVAL_" + i);
            }
            Check(motor.transform.position == playerPosition && (int)Read(director, "spawnedRivals") == spawned &&
                director.StrategicOrderCount == orders && (Vector3)Read(director, "pacingTravelDirection") == savedHeading &&
                (float)Read(director, "pacingTravelSpeed") == savedSpeed && (int)Read(director, "pressureHomeCursor") == savedCursor,
                "Actual-map pressure probes preserve actors, roster, orders and query state");
        }

        private static bool TryPressureProbeGround(Terrain[] tiles, Vector3 point, out float height)
        {
            // Read native TerrainData independently of the director's cached
            // tile metadata and SampleHeight path, including coast and slope.
            for (int i = 0; i < tiles.Length; i++)
            {
                Terrain tile = tiles[i];
                if (tile == null || tile.terrainData == null) continue;
                TerrainData data = tile.terrainData;
                Vector3 local = point - tile.transform.position;
                if (local.x < 0f || local.z < 0f || local.x > data.size.x || local.z > data.size.z) continue;
                float u = local.x / data.size.x, v = local.z / data.size.z;
                height = tile.transform.position.y + data.GetInterpolatedHeight(u, v);
                if (height > -37.35f && data.GetInterpolatedNormal(u, v).y >= .78f) return true;
            }
            height = 0f;
            return false;
        }

        private static void VerifyMinimapCoordinates()
        {
            var map = (MaskableGraphic)Read(awareness, "minimap");
            float heading = (float)Read(map, "heading") * Mathf.Deg2Rad;
            Vector2 center = (Vector2)Read(map, "viewCenter");
            Vector2 right = (Vector2)Call(map, "ViewWorldPoint", Vector2.right);
            Vector2 up = (Vector2)Call(map, "ViewWorldPoint", Vector2.up);
            Check((bool)Read(map, "HasTerrain") && !map.raycastTarget &&
                (right - center - new Vector2(Mathf.Cos(heading), -Mathf.Sin(heading)) * 120f).sqrMagnitude < .001f &&
                (up - center - new Vector2(Mathf.Sin(heading), Mathf.Cos(heading)) * 120f).sqrMagnitude < .001f,
                "Native minimap uses terrain and matches sound bearings across the full local range");
        }

        private static void VerifyCompoundCrowdCapacity()
        {
            var positions = (Vector3[])Read(director, "rivalSpatialPositions");
            var kinds = (byte[])Read(director, "strategicKinds");
            var expiry = (float[])Read(director, "strategicUntil");
            var destinations = (Vector3[])Read(director, "strategicWaypoints");
            Vector3 rally = new Vector3(-895f, 0f, -895f);
            for (int i = 0; i < 12 &&
                (int)Call(director, "CountRivalsAround", rally, 65f, 6) != 0; i++)
                rally.x += 140f;
            Require((int)Call(director, "CountRivalsAround", rally, 65f, 6) == 0,
                "NO_EMPTY_RALLY_FOR_CAPACITY_FIXTURE");
            byte[] originalKinds = (byte[])kinds.Clone();
            float[] originalExpiry = (float[])expiry.Clone();
            Vector3[] originalDestinations = (Vector3[])destinations.Clone();
            float now = Time.time;
            int assigned = 0, last = -1;
            try
            {
                // Use real registered rivals. Alter only pending destinations,
                // then restore every order before the next simulation frame.
                Array.Clear(kinds, 0, kinds.Length);
                for (int i = 0; i < rivals.Length && assigned < 6; i++)
                {
                    if (rivalHealth[i] == null || rivalHealth[i].IsDead) continue;
                    Vector3 offset = positions[i] - rally;
                    offset.y = 0f;
                    if (offset.sqrMagnitude < 65f * 65f) continue;
                    kinds[i] = 2;
                    expiry[i] = now + 45f;
                    destinations[i] = rally;
                    last = i;
                    assigned++;
                }
                Require(assigned == 6, "RALLY_CAPACITY_NEEDS_SIX_LIVE_RIVALS");
                bool full = !(bool)Call(director, "HasCompoundCapacity", rally, now);
                expiry[last] = now;
                Check(full && (bool)Call(director, "HasCompoundCapacity", rally, now),
                    "A compound counts in-flight rival arrivals and releases space when orders expire");
            }
            finally
            {
                Array.Copy(originalKinds, kinds, kinds.Length);
                Array.Copy(originalExpiry, expiry, expiry.Length);
                Array.Copy(originalDestinations, destinations, destinations.Length);
            }
        }

        private static void VerifyLootPlan()
        {
            // Filled from the production compound plan and actual choice array;
            // no planner reimplementation or generated expected loot fixture.
            var world = Object.FindFirstObjectByType<AarisWeaponLootWorld>();
            Require(world != null, "LOOT_WORLD_MISSING");
            AarisCompoundLootPlan plan = world.CompoundPlan;
            Require(plan != null, "COMPOUND_PLAN_MISSING");
            VerifyEveryAuthoredResidentialHome(plan);
            VerifyRuntimeCompoundReceipts(world);
            Check(plan.AuthoredHomeCount == 88 && plan.PremiumHomeCount == 16 &&
                plan.HomeCount == 88 + world.RuntimeCompoundCount,
                "Actual authored economy has 16 premium anchors, 72 static basic packs and ready expansion packs");
            VerifyCompoundTierBoundaries();
            var choices = (AarisWeaponSpec[])Read(world, "choices");
            for (int i = 0; i < plan.HomeCount; i++)
            {
                AarisCompoundLootPlan.Home home = plan.GetHome(i);
                AarisWeaponSpec first = choices[home.FirstIndex];
                Require(first != null && first.Valid && first.category != "Pistol", "EMPTY_OR_PISTOL_ONLY_HOME_" + home.Origin);
                Require(home.SecondIndex >= 0 && home.ThirdIndex >= 0 &&
                    choices[home.SecondIndex] == null && choices[home.ThirdIndex] == null,
                    "SURVIVAL_ITEM_SLOTS_OVERLAP_WEAPONS_" + home.Origin);
                if (home.IsPremium) Require(first.id == "BattleRifle" || first.id == "DMR" || first.id == "Sniper",
                    "PREMIUM_HOME_HAS_NO_PREMIUM_PRIMARY_" + home.Origin);
                else Require(first.id == "SMG" || first.id == "AssaultRifle" || first.id == "Shotgun",
                    "BASIC_HOME_HAS_NO_BASIC_PRIMARY_" + home.Origin);
            }
            Check(true, "Every actual home has a primary plus separate medical/ammo slots");
            Check(tactical.GuaranteedCompoundCount == plan.HomeCount,
                "Medical streaming registered every authored compound survival pack");
            var sites = (IList)Read(tactical, "medicalSites");
            for (int i = 0; i < plan.HomeCount; i++)
            {
                var home = plan.GetHome(i);
                bool ammo = false, medical = false, premiumArmor = false;
                foreach (object site in sites)
                {
                    int index = (int)Read(site, "compoundCandidate");
                    string kind = Read(site, "kind").ToString();
                    if (index == home.SecondIndex && kind == "Ammo" && (int)Read(site, "rounds") >= 30) ammo = true;
                    if (index == home.ThirdIndex && kind == "Medkit") medical = true;
                    if (index == home.FirstIndex && (bool)Read(site, "premiumArmor")) premiumArmor = true;
                }
                Require(ammo && medical && (!home.IsPremium || premiumArmor), "INCOMPLETE_COMPOUND_SURVIVAL_PACK_" + home.Origin);
            }
            Check(true, "Every registered static and placed-home pack contains ammunition and healing; premium anchors add armor");
        }

        private static void Warmup()
        {
            if (Time.time - phaseStarted < 3f) return;
            ResetMarkerObservations();
            BeginMeasuredMatchContext();
            mainRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 4);
            gcRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 4);
            // Per-invocation samples avoid smuggling cadence-idle zero frames
            // into the stated <0.2ms director-turn budget.
            const ProfilerRecorderOptions options = ProfilerRecorderOptions.StartImmediately |
                ProfilerRecorderOptions.CollectOnlyOnCurrentThread | ProfilerRecorderOptions.WrapAroundWhenCapacityReached;
            directorRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "Aaris.MatchDirector.Pacing", DirectorMarkerCapacity, options);
            soundRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "Aaris.TacticalHUD.Tick", SoundMarkerCapacity, options);
            publishRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "Aaris.TacticalSound.Publish", PublishMarkerCapacity, options);
            Require(mainRecorder.Valid && gcRecorder.Valid && directorRecorder.Valid && soundRecorder.Valid && publishRecorder.Valid,
                "REQUIRED_PROFILER_MARKER_UNAVAILABLE");
            frameCount = 0;
            initialFrame = Time.frameCount + 2;
            sampleStarted = Time.time;
            nextSound = 0f;
            nativeTicksAtStart = director.PacingTickCount;
            inspectedPacingTick = -1;
            peakPressureReservations = 0;
            measuredStrategicKinds = (byte[])Read(director, "strategicKinds");
            measuredStrategicUntil = (float[])Read(director, "strategicUntil");
            report.aliveAtSampleStart = (int)Read(director, "activeRivals");
            phase = 8;
        }

        private static void Sample()
        {
            if (director.PacingTickCount != inspectedPacingTick)
            {
                inspectedPacingTick = director.PacingTickCount;
                int pressure = 0, living = 0;
                for (int i = 0; i < measuredStrategicKinds.Length; i++)
                {
                    if (rivalHealth[i] == null || rivalHealth[i].IsDead) continue;
                    living++;
                    if (measuredStrategicKinds[i] == 1 && measuredStrategicUntil[i] > Time.time) pressure++;
                }
                Require(living == 100, "NATIVE_STRESS_WINDOW_LOST_A_LIVING_RIVAL");
                peakPressureReservations = Mathf.Max(peakPressureReservations, pressure);
                Require(pressure <= 3, "SUSTAINED_DIRECTOR_PRESSURE_RESERVATION_CAP_EXCEEDED");
            }
            Require(report.measuredDeaths == 0, "NATIVE_STRESS_WINDOW_OBSERVED_A_RIVAL_FATALITY");
            if (Time.time >= nextSound)
            {
                nextSound = Time.time + .2f;
                AarisTacticalAwareness.PublishSound((AarisTacticalSoundKind)(Time.frameCount % 3),
                    motor.transform.position + new Vector3(14f, 0f, 16f), -90000 - Time.frameCount % 12);
            }
            // The row index belongs to this observation pass, not necessarily
            // the frame in which the marker executed or a counter was flushed.
            ObserveProfilerMarkers(Time.frameCount, Time.frameCount > initialFrame ? frameCount : -1);
            if (Time.frameCount <= initialFrame) return;
            Require(frameCount < FrameCapacity, "PROFILE_SAMPLE_CAPACITY_EXCEEDED");
            frameSamples[frameCount] = Time.unscaledDeltaTime * 1000d;
            mainSamples[frameCount] = mainRecorder.LastValue / 1000000d;
            gcSamples[frameCount] = gcRecorder.LastValue;
            frameCount++;
            if (Time.time - sampleStarted < sampleSeconds || frameCount < 120) return;
            mainRecorder.Stop(); gcRecorder.Stop(); directorRecorder.Stop(); soundRecorder.Stop(); publishRecorder.Stop();
            // Stop may make a tail sample visible. Preserve its distinct pass
            // rather than pretending it was available during the last row poll.
            ObserveProfilerMarkers(Time.frameCount, frameCount - 1, afterStop: true);
            report.measuredFrames = frameCount;
            report.sampleSeconds = Time.time - sampleStarted;
            report.frameMs = Summarize(frameSamples, frameCount);
            report.mainThreadMs = Summarize(mainSamples, frameCount);
            report.gcBytesPerFrame = Summarize(gcSamples, frameCount);
            report.directorTickMs = SummarizeRecorder(directorRecorder, out double directorTotal);
            report.soundTickMs = SummarizeRecorder(soundRecorder, out double soundTotal);
            report.publishTickMs = SummarizeRecorder(publishRecorder, out _);
            report.directorCpuMsPerFrame = directorTotal / frameCount;
            report.soundCpuMsPerFrame = soundTotal / frameCount;
            report.actualPacingTicks = director.PacingTickCount - nativeTicksAtStart;
            report.actualSoundTicks = report.soundTickMs.samples;
            report.aliveAtSampleEnd = (int)Read(director, "activeRivals");
            EndMeasuredMatchContext();
            Check(report.measuredDeaths == 0 && report.aliveAtSampleStart == 100 && report.aliveAtSampleEnd == 100,
                "All 100 genuinely spawned logical rivals remain alive throughout the controlled native stress window");
            report.strategicOrders = director.StrategicOrderCount;
            report.peakPressureReservations = peakPressureReservations;
            Check(peakPressureReservations <= 3, "Live player-pressure reservations stay capped across native pacing turns",
                "raw live reservation peak=" + peakPressureReservations);
            Check(report.directorTickMs.samples >= 10 && report.soundTickMs.samples >= 30 &&
                report.mainThreadMs.maximum > 0d, "Native profiler captured active director/HUD work and real frame timings");
            Check(report.directorTickMs.p95 <= .2d,
                "Measured Linux host director-turn P95 stays within 0.2ms",
                report.directorTickMs.p95.ToString("F6", CultureInfo.InvariantCulture) + "ms; not a handset measurement");
            Check(report.actualPacingTicks <= Mathf.CeilToInt((float)report.sampleSeconds / .5f) + 2 &&
                report.actualPacingTicks >= Mathf.FloorToInt((float)report.sampleSeconds) - 2,
                "Director stays within the requested 0.5–1.0 second cadence");
            int moved = 0;
            for (int i = 0; i < rivals.Length; i++)
            {
                var actor = rivals.GetValue(i) as Component;
                if (actor != null && (actor.transform.position - rivalOrigins[i]).sqrMagnitude > .25f) moved++;
            }
            Check(moved > 20 && director.StrategicOrderCount > 0,
                "Distant actors actually move while strategic orders are issued", "movingRivals=" + moved);
            WriteSamples();
            DisposeRecorders();
            RestoreNativeStressPopulation();
            Check(report.stressRivalHealthRestored == 100,
                "Original current and maximum health restored on every stress-fixture rival");
            // Start from the same public reset used for a fresh event; a slow
            // test host may legitimately reach the automatic first deadline
            // during profiling. Reset is tested, rather than assuming its clock.
            supply.ResetForNewMatch();
            float due = (float)Read(supply, "nextDropElapsed");
            Check(!supply.TryScheduleDrop(due - .1f), "Supply cannot launch before its production schedule deadline");
            Check(supply.TryScheduleDrop(due) && supply.Phase == AarisTacticalAirdrop.AirdropPhase.Flyover && supply.HasMarker,
                "Scheduled supply launches a visible aircraft and compass marker");
            Vector3 center = director.SafeZoneCenter;
            Vector3 landing = supply.LandingPosition;
            float dx = landing.x - center.x, dz = landing.z - center.z;
            Check(dx * dx + dz * dz < director.SafeZoneRadius * director.SafeZoneRadius,
                "Supply landing point lies inside the current safe circle");
            BeginSupplyAudioObservation();
            phaseStarted = Time.time;
            previousDropHeight = float.PositiveInfinity;
            descentFrames = 0; descentTravel = 0f;
            phase = 9;
        }

        private static void SupplyFlight()
        {
            Require(Time.time - phaseStarted < 45f, "SUPPLY_DESCENT_TIMEOUT");
            ObserveSupplyAudio();
            if (supply.Phase == AarisTacticalAirdrop.AirdropPhase.Descending)
            {
                float y = supply.CratePosition.y;
                if (descentFrames > 0)
                {
                    Require(y <= previousDropHeight + .01f, "SUPPLY_CRATE_ASCENDED_DURING_DESCENT");
                    descentTravel += previousDropHeight - y;
                }
                previousDropHeight = y;
                descentFrames++;
                return;
            }
            if (supply.Phase != AarisTacticalAirdrop.AirdropPhase.Landed) return;
            report.supplyDescentFrames = descentFrames;
            Check(descentFrames >= 30 && descentTravel > 100f &&
                (supply.CratePosition - supply.LandingPosition).sqrMagnitude < .01f && supply.HasLoot,
                "Supply descends through real frames and lands precisely with loot");
            VerifySupplyAudioObservation();
            GameObject smoke = (GameObject)Read(supply, "smoke");
            Check(smoke.activeInHierarchy && smoke.GetComponentsInChildren<Renderer>().Length == 1 &&
                supply.GetComponentsInChildren<ParticleSystem>(true).Length == 0 &&
                smoke.GetComponent<MeshFilter>().sharedMesh.GetIndexCount(0) == 36,
                "Red smoke uses one twelve-triangle ribbon and no particle stack");
            byte[] kinds = (byte[])Read(director, "strategicKinds");
            int responders = 0;
            for (int i = 0; i < kinds.Length; i++)
                if (kinds[i] == 3 && director.TryGetStrategicWaypoint(i, Time.time, out _)) responders++;
            Check(responders > 0 && responders <= 6, "Rivals receive bounded tactical supply approaches", "responders=" + responders);
            phase = 10;
            phaseStarted = Time.time;
        }

        private static void SupplyLootAndMovement()
        {
            // Only fixture setup moves the test player. Production director
            // position immutability was asserted separately above.
            PlacePlayer(supply.LandingPosition + Vector3.right * .9f + Vector3.up * .1f);
            Set(tactical, "medkits", 0);
            int beforeCount = AarisTacticalAwareness.PlayerEliminations;
            bool collected = (bool)Call(typeof(AarisDeathCrateWorld), "TryLootNearest", motor.transform, inventory);
            Check(collected && inventory.HasGun && inventory.Current.Spec.category == "Sniper" &&
                inventory.Current.Magazine > 0 && inventory.Current.Reserve >= inventory.Current.Spec.reserveAmmo &&
                health.HelmetDurability >= 120f && health.VestDurability >= 150f && (int)Read(tactical, "medkits") >= 3,
                "Actual supply pickup grants sniper, ammunition, level-three armor and medkits");
            Component victim = null;
            for (int i = 0; i < rivals.Length; i++)
            {
                var candidate = rivals.GetValue(i) as Component;
                if (candidate != null && !candidate.GetComponent<AarisOfflineHealth>().IsDead &&
                    ((byte[])Read(director, "strategicKinds"))[i] != 3) { victim = candidate; break; }
            }
            Require(victim != null, "NO_LIVE_RIVAL_FOR_KILL_CONFIRMATION");
            var victimHealth = victim.GetComponent<AarisOfflineHealth>();
            victimHealth.ApplyHitDamage(10000f, motor.gameObject, true);
            Check(victimHealth.IsDead && victimHealth.KillingHeadshot &&
                AarisTacticalAwareness.PlayerEliminations == beforeCount + 1,
                "Real rival death produces a headshot elimination confirmation");
            BeginRivalSupplyArrival();
        }

        private static void BeginRivalSupplyArrival()
        {
            var kinds = (byte[])Read(director, "strategicKinds");
            supplyRival = null;
            for (int i = 0; i < rivals.Length; i++)
            {
                var candidate = rivals.GetValue(i) as Component;
                if (candidate == null || candidate.GetComponent<AarisOfflineHealth>().IsDead || kinds[i] != 3) continue;
                supplyRival = candidate; supplyRivalSlot = i; break;
            }
            Require(supplyRival != null, "NO_ASSIGNED_RIVAL_FOR_SUPPLY_ARRIVAL");
            // The earlier test ran all 100 rivals normally around the real
            // event. Isolate the chosen actor's final pickup here so another
            // rival cannot kill the subject or consume its crate at random.
            SetSupplyArrivalCompetition(false);
            var receiver = supplyRival.GetComponent<AarisOfflineHealth>();
            receiver.RestoreHealth(receiver.MaximumHealth);
            Vector3 sector = Vector3.zero, point = default;
            // The live crate can land beside a coast or steep slope. Use a
            // grounded approach while retaining both fixture distances.
            for (int bearing = 0; bearing < 8; bearing++)
            {
                Vector3 direction = Quaternion.AngleAxis(45f * bearing, Vector3.up) * Vector3.right;
                point = supply.LandingPosition + direction * 6f;
                object[] ground = { point.x, point.z, 0f, 0f };
                if (!(bool)Call(director, "TryGetGround", ground)) continue;
                point.y = (float)ground[2] + .08f;
                if (!(bool)Call(director, "SpawnClear", point)) continue;
                sector = direction;
                break;
            }
            Require(sector != Vector3.zero, "RIVAL_ARRIVAL_FIXTURE_HAS_NO_GROUNDED_APPROACH");
            var body = supplyRival.GetComponent<CharacterController>();
            bool wasEnabled = body != null && body.enabled;
            if (body != null) body.enabled = false;
            supplyRival.transform.SetPositionAndRotation(point, Quaternion.LookRotation(-sector));
            if (body != null) body.enabled = wasEnabled;
            Set(supplyRival, "horizontalVelocity", Vector3.zero);
            Set(supplyRival, "verticalSpeed", 0f);
            Set(supplyRival, "target", null);
            Set(supplyRival, "targetHealth", null);
            Set(supplyRival, "engagedOpponent", null);
            Set(supplyRival, "canSee", false);
            Set(supplyRival, "recentRivalAttackerUntil", 0f);
            Set(supplyRival, "coverUntil", 0f);
            Set(supplyRival, "healingUntil", 0f);
            Set(supplyRival, "nextThink", Time.time + 20f);
            Set(supplyRival, "nextSupplyLootAt", Time.time);
            Set(supplyRival, "nextFarSimulation", Time.time);
            Set(supplyRival, "lastSimulationTime", Time.time);
            Set(supplyRival, "lastMovementTime", Time.time);
            Set(supplyRival, "virtualMotionActive", false);
            Call(director, "TrackRivalPosition", supplyRivalSlot, supplyRival, point);
            var waypoints = (Vector3[])Read(director, "strategicWaypoints");
            var until = (float[])Read(director, "strategicUntil");
            // Start six metres from cargo, eight metres from the assigned
            // fourteen-metre cover sector: the production resolver must latch
            // the final approach and retain it on every subsequent turn.
            waypoints[supplyRivalSlot] = supply.LandingPosition + sector * 14f;
            until[supplyRivalSlot] = Time.time + 25f;
            object loot = Read(supply, "loot");
            int id = (int)Call(loot, "SpawnSupply", supply.LandingPosition, inventory.Current.Spec, (uint)0x51554133);
            Require(id > 0, "RIVAL_SUPPLY_FIXTURE_RECEIPT_FAILED");
            Set(supply, "supplyId", id);
            var ids = (int[])Read(supply, "supplyIds");
            ids[Mathf.Clamp(supply.DropRevision - 1, 0, ids.Length - 1)] = id;
            Require(director.TryGetStrategicWaypoint(supplyRivalSlot, Time.time, out Vector3 first) &&
                (first - supply.LandingPosition).sqrMagnitude < .001f,
                "SUPPLY_FINAL_APPROACH_NOT_LATCHED_FROM_COVER_SECTOR");
            Require(director.TryGetStrategicWaypoint(supplyRivalSlot, Time.time, out Vector3 next) && first == next,
                "SUPPLY_FINAL_APPROACH_OSCILLATES_BACK_TO_COVER_SECTOR");
            supplyRivalExpectedMedkits = Mathf.Min(4, (int)Read(supplyRival, "medkits") + 3);
            supplyRivalStart = point;
            supplyRivalFrames = 0;
            PlacePlayer(naturalGroundPosition + Vector3.up * .1f);
            Physics.SyncTransforms();
            phaseStarted = Time.time;
            phase = 15;
        }

        private static void RivalSupplyArrival()
        {
            var receiver = supplyRival != null ? supplyRival.GetComponent<AarisOfflineHealth>() : null;
            Require(receiver != null && !receiver.IsDead,
                "SUPPLY_ARRIVAL_RIVAL_DIED: " + (receiver != null && receiver.KillingAttacker != null
                    ? receiver.KillingAttacker.name : "no attacker"));
            supplyRivalFrames++;
            var weapon = Read(supplyRival, "carriedGun") as AarisWeaponSpec;
            bool collected = receiver.HelmetDurability >= 120f && receiver.VestDurability >= 150f &&
                weapon != null && weapon.id == inventory.Current.Spec.id &&
                (int)Read(supplyRival, "medkits") >= supplyRivalExpectedMedkits;
            if (!collected)
            {
                Require(Time.time - phaseStarted < 15f, "RIVAL_STOPPED_OUTSIDE_SUPPLY_PICKUP_REACH");
                return;
            }
            Check(supplyRivalFrames >= 3 && Vector3.Distance(supplyRival.transform.position, supplyRivalStart) > 3f &&
                Vector3.Distance(supplyRival.transform.position, supply.LandingPosition) <= 2.55f,
                "Assigned rival walks the last six metres into real cargo pickup reach",
                "arrival frames=" + supplyRivalFrames);
            Check((int)Read(supplyRival, "carriedMagazine") > 0 && (int)Read(supplyRival, "carriedReserve") > 0,
                "Ordinary rival update consumes supply gun, ammunition, armor and medkits");
            SetSupplyArrivalCompetition(true);
            Set(supplyRival, "nextThink", Time.time);
            BuildMovementFixture();
            phase = 11;
        }

        private static void SetSupplyArrivalCompetition(bool restore)
        {
            float heldUntil = Time.time + 20f;
            for (int i = 0; i < rivals.Length; i++)
            {
                var actor = rivals.GetValue(i) as Component;
                if (actor == null || actor == supplyRival) continue;
                if (!restore)
                {
                    rivalAttackDeadlines[i] = (float)Read(actor, "nextAttack");
                    rivalSupplyDeadlines[i] = (float)Read(actor, "nextSupplyLootAt");
                }
                Set(actor, "nextAttack", restore ? rivalAttackDeadlines[i] : heldUntil);
                Set(actor, "nextSupplyLootAt", restore ? rivalSupplyDeadlines[i] : heldUntil);
            }
        }

        private static void BuildMovementFixture()
        {
            fixture = new GameObject("QA open traversal and tactical physics fixture");
            movementOrigin = naturalGroundPosition + new Vector3(0f, 20f, 0f);
            Box("Flat support", movementOrigin + new Vector3(0f, -.5f, 15f), new Vector3(60f, 1f, 60f));
            Box("Low step 12cm", movementOrigin + new Vector3(0f, .06f, 3f), new Vector3(4f, .12f, 1.2f));
            Box("Low step 24cm", movementOrigin + new Vector3(0f, .12f, 4.2f), new Vector3(4f, .24f, 1.2f));
            Box("Low step 36cm", movementOrigin + new Vector3(0f, .18f, 6f), new Vector3(4f, .36f, 2.4f));
            Box("Open entrance left jamb", movementOrigin + new Vector3(-1.05f, 1.2f, 10f), new Vector3(.45f, 2.4f, 1f));
            Box("Open entrance right jamb", movementOrigin + new Vector3(1.05f, 1.2f, 10f), new Vector3(.45f, 2.4f, 1f));
            Box("Glancing wall", movementOrigin + new Vector3(1.5f, 1.2f, 19f), new Vector3(.3f, 2.4f, 16f));
            PlacePlayer(movementOrigin + Vector3.up * .08f);
            battle.TryStand();
            movementStarted = movementLastProgress = Time.time;
            movementBestZ = 0f;
            movementCorner = false;
            motor.SetEditorLocomotionQAInput(Vector2.up);
            motor.ToggleAutoSprint();
        }

        private static BoxCollider Box(string name, Vector3 center, Vector3 size)
        {
            var item = new GameObject(name, typeof(BoxCollider));
            item.transform.SetParent(fixture.transform, true);
            item.transform.position = center;
            var collider = item.GetComponent<BoxCollider>();
            collider.size = size;
            return collider;
        }

        private static void Movement()
        {
            float z = motor.transform.position.z - movementOrigin.z;
            if (z > movementBestZ + .03f) { movementBestZ = z; movementLastProgress = Time.time; }
            Require(Time.time - movementLastProgress < 1.5f, "PLAYER_SNAGGED_ON_OPEN_TRAVERSAL_FIXTURE");
            Require(Time.time - movementStarted < 12f, "PLAYER_TRAVERSAL_TIMEOUT");
            if (z > 12f && !movementCorner)
            {
                Check(true, "Native sprint traverses three low steps and an open entrance");
                movementCorner = true;
                motor.SetEditorLocomotionQAInput(new Vector2(.7f, 1f).normalized);
            }
            if (!movementCorner || z < 20f) return;
            Check(motor.transform.position.x - movementOrigin.x < 1.6f,
                "Actual capsule glances along a wall while retaining forward progress");
            motor.SetEditorLocomotionQAInput(Vector2.zero);
            motor.CancelAutoSprint();
            PlacePlayer(movementOrigin + new Vector3(-10f, .08f, 0f));
            BeginSoundProducerIntegration();
        }

        private static void TacticalActions()
        {
            if (Time.time - phaseStarted < .4f || !capsule.isGrounded) return;
            if (tacticalActionStep == 0)
            {
                VerifyCanceledGrenadeReleases();
                tactical.SetGrenadeAim(true);
                trajectory.RefreshPreview();
                Check(trajectory.Visible && trajectory.HasImpact && Convert.ToInt32(Read(trajectory, "SampleCount")) == 24,
                    "Held grenade aim shows a twenty-four-point collision-aware trajectory");
                Vector3 clearImpact = trajectory.PredictedImpact;
                Vector3 forward = motor.AimCamera.transform.forward; forward.y = 0f; forward.Normalize();
                var blocker = Box("Temporary trajectory obstruction", motor.transform.position + forward * 4f + Vector3.up * 2f,
                    new Vector3(4f, 4f, .3f));
                Physics.SyncTransforms();
                trajectory.RefreshPreview();
                Check(trajectory.HasImpact && Vector3.Distance(motor.transform.position, trajectory.PredictedImpact) + 1f <
                    Vector3.Distance(motor.transform.position, clearImpact), "Trajectory stops at native intervening cover");
                blocker.gameObject.SetActive(false);
                Physics.SyncTransforms();
                trajectory.RefreshPreview();
                RequestScreenshot("grenade-trajectory-preview");
                tacticalActionStep = 1;
                return;
            }
            if (tacticalActionStep == 1)
            {
                object[] launch = { Vector3.zero, Vector3.zero, Vector3.zero };
                Check((bool)Call(tactical, "TryGetGrenadePreview", launch), "Preview receives a valid production throw pose");
                int grenades = (int)Read(tactical, "fragGrenades");
                var touch = (MonoBehaviour)Read(tactical, "fragTouch");
                var pointer = GrenadePointer(touch, 41);
                ExecuteEvents.Execute(touch.gameObject, pointer, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(touch.gameObject, pointer, ExecuteEvents.pointerUpHandler);
                AarisOfflineFragGrenade grenade = null;
                foreach (var candidate in Object.FindObjectsByType<AarisOfflineFragGrenade>(FindObjectsSortMode.None))
                    if ((GameObject)Read(candidate, "owner") == motor.gameObject) { grenade = candidate; break; }
                Check(grenade != null && (int)Read(tactical, "fragGrenades") == grenades - 1,
                    "A valid touch release spends exactly one grenade and creates the real projectile");
                var body = grenade.GetComponent<Rigidbody>();
                Check(body != null && Vector3.Distance(body.position, (Vector3)launch[1]) < .1f &&
                    Vector3.Distance(body.linearVelocity, (Vector3)launch[2]) < .1f,
                    "Actual grenade launch matches preview origin and velocity");
                tactical.SetGrenadeAim(false);
                trajectory.ResetForNewMatch();
                Check(!trajectory.Visible, "Throw/cancel clears trajectory presentation");
                var gun = inventory.Current;
                Require(gun != null && gun.Magazine < gun.Spec.magazineSize, "TACTICAL_RELOAD_FIXTURE_HAS_NO_ACCEPTED_SHOT");
                int magazine = gun.Magazine, reserve = gun.Reserve;
                Require(inventory.Reload(), "TACTICAL_RELOAD_FIXTURE_RELOAD_FAILED");
                wallsBeforeDeployment = gloo.Count;
                gloo.BeginAim();
                Check(gloo.Aiming && gloo.PlacementValid && !(bool)Read(gun, "reloading") &&
                    gun.Magazine == magazine && gun.Reserve == reserve,
                    "Gloo aim immediately cancels reload while preserving all ammunition");
                RequestScreenshot("gloo-placement-preview");
                tacticalActionStep = 2;
                return;
            }
            if (PresentationBeforeGlooRelease()) return;
            gloo.ReleaseAndDeploy();
            Check(!gloo.Aiming && gloo.Count == wallsBeforeDeployment - 1, "Valid release places one wall in the accepting frame");
            motor.ToggleAutoSprint();
            motor.SetEditorLocomotionQAInput(Vector2.up);
            Check(motor.IsAutoSprinting, "Sprint can follow tactical deployment immediately");
            motor.SetEditorLocomotionQAInput(Vector2.zero);
            motor.CancelAutoSprint();
            gloo.ResetForNewMatch();
            Check(!gloo.Aiming && !trajectory.Visible, "Tactical preview reset is idempotent");
            PresentationAfterGlooDeployment();
            phaseStarted = Time.unscaledTime;
            phase = 13;
        }

        private static Rect ScreenBounds(RectTransform transform)
        {
            var corners = new Vector3[4];
            transform.GetWorldCorners(corners);
            Vector2 min = corners[0], max = corners[0];
            for (int i = 1; i < corners.Length; i++)
            {
                min = Vector2.Min(min, corners[i]);
                max = Vector2.Max(max, corners[i]);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static void VerifyCompassClearance()
        {
            if (HeadlessSimulation)
            {
                report.renderedChecksNotExecuted.Add("Landscape compass/HP/control clearance: requires the rendered UI gate");
                return;
            }
            Canvas.ForceUpdateCanvases();
            Rect compass = ScreenBounds((RectTransform)Read(awareness, "compassRoot"));
            Rect medkit = ScreenBounds(((Image)Read(tactical, "medicalBacking")).rectTransform);
            Rect armor = ScreenBounds((RectTransform)((RectTransform)Read(tactical, "safe")).Find("Protection"));
            // Eight actual display pixels of separation at this native
            // rendered resolution; screenshots also retain the full layout.
            compass.xMin -= 8f; compass.xMax += 8f;
            compass.yMin -= 8f; compass.yMax += 8f;
            Check(!compass.Overlaps(medkit) && !compass.Overlaps(armor),
                "Rendered compass retains clearance from medkit and armor controls",
                Screen.width + "x" + Screen.height + "; eight-pixel expanded compass bounds");
            var feedback = motor.GetComponent<AarisCombatFeedbackHUD>();
            Require(feedback != null, "NATIVE_HP_HUD_MISSING");
            Rect hp = default;
            bool foundHp = false;
            foreach (var candidate in ((Canvas)Read(feedback, "canvas")).GetComponentsInChildren<RectTransform>(true))
                if (candidate.name == "HP background") { hp = ScreenBounds(candidate); foundHp = true; break; }
            Require(foundHp, "NATIVE_HP_BACKGROUND_MISSING");
            var compassRoot = (RectTransform)Read(awareness, "compassRoot");
            bool leftMarkerObserved = false;
            foreach (var label in compassRoot.GetComponentsInChildren<Text>(false))
            {
                Rect bounds = ScreenBounds(label.rectTransform);
                Require(!bounds.Overlaps(hp), "COMPASS_LABEL_OVERLAPS_HP_" + label.name);
                if (label.name == "DROP" && bounds.center.x < Screen.width * .45f) leftMarkerObserved = true;
            }
            Check(leftMarkerObserved, "Left-bearing supply marker label clears the actual HP panel",
                "All currently visible compass label rectangles tested against native HP bounds");
        }

        private static PointerEventData GrenadePointer(MonoBehaviour touch, int id)
        {
            var rect = (RectTransform)touch.transform;
            var hit = new RaycastResult
            {
                gameObject = touch.gameObject,
                module = touch.GetComponentInParent<GraphicRaycaster>()
            };
            return new PointerEventData(EventSystem.current)
            {
                pointerId = id,
                button = PointerEventData.InputButton.Left,
                position = RectTransformUtility.WorldToScreenPoint(null, rect.TransformPoint(rect.rect.center)),
                pointerCurrentRaycast = hit,
                pointerPressRaycast = hit
            };
        }

        private static void VerifyCanceledGrenadeReleases()
        {
            // Exercise the production Q-up dispatch target and actual uGUI
            // pointer interfaces. A stale Button click is deliberately sent
            // after cancellation, matching the mobile input regression.
            if (Read(inventory, "stowed") == null)
                Require(inventory.TryPickup(inventory.Current.CaptureState(), out _), "SECOND_WEAPON_FIXTURE_PICKUP_FAILED");
            Canvas.ForceUpdateCanvases();
            var touch = (MonoBehaviour)Read(tactical, "fragTouch");
            Require(touch != null && EventSystem.current != null, "GRENADE_TOUCH_HANDLER_MISSING");
            var pointer = GrenadePointer(touch, 41);
            int grenadeCount = (int)Read(tactical, "fragGrenades");
            Require(grenadeCount > 0, "GRENADE_CANCEL_FIXTURE_EMPTY");
            for (int path = 0; path < 2; path++)
            {
                for (int action = 0; action < 3; action++)
                {
                    if (path == 0) tactical.SetGrenadeAim(true);
                    else ExecuteEvents.Execute<IPointerDownHandler>(touch.gameObject, pointer, ExecuteEvents.pointerDownHandler);
                    trajectory.RefreshPreview();
                    Require(tactical.GrenadeAiming && trajectory.Visible, "GRENADE_PRESS_NOT_ACCEPTED_BEFORE_CANCEL");
                    if (action == 0)
                    {
                        battle.SetFireHeld(false);
                        int sequence = battle.AttackSequence;
                        Set(director, "lastPlayerCombatAt", Time.time - 20f);
                        battle.SetFireHeld(true);
                        battle.SetFireHeld(false);
                        if (path == 0)
                        {
                            Require(battle.AttackSequence == sequence + 1, "REAL_OUTGOING_SHOT_WAS_NOT_ACCEPTED");
                            float[] deadlines = (float[])Read(director, "strategicUntil");
                            byte[] kinds = (byte[])Read(director, "strategicKinds");
                            var before = (float[])deadlines.Clone();
                            Set(director, "nextMatchPacingAt", 0f);
                            director.TickMatchPacing(Time.time);
                            Require(Mathf.Abs((float)Read(director, "lastPlayerCombatAt") - Time.time) < .001f,
                                "ACCEPTED_OUTGOING_FIRE_DID_NOT_RESET_QUIET_TIMER");
                            for (int i = 0; i < kinds.Length; i++)
                                Require(kinds[i] != 1 || deadlines[i] <= before[i], "PRESSURE_ORDER_ADDED_DURING_ACCEPTED_OUTGOING_FIRE");
                            Check(true, "Accepted outgoing fire resets quiet pacing and suppresses fresh player-pressure orders");
                        }
                    }
                    else if (action == 1) Require(inventory.SwapWeapons(), "CANCELED_GRENADE_SWAP_NOT_ACCEPTED");
                    else gloo.BeginAim();
                    if (path == 0) Call(tactical, "CommitGrenadeAim");
                    else
                    {
                        ExecuteEvents.Execute<IPointerUpHandler>(touch.gameObject, pointer, ExecuteEvents.pointerUpHandler);
                        ExecuteEvents.Execute<IPointerClickHandler>(touch.gameObject, pointer, ExecuteEvents.pointerClickHandler);
                    }
                    Check(!tactical.GrenadeAiming && !trajectory.Visible && (int)Read(tactical, "fragGrenades") == grenadeCount,
                        "Canceled grenade release cannot consume ammunition",
                        (path == 0 ? "Q dispatch" : "uGUI pointer and stale click") + "; cancel=" +
                        (action == 0 ? "fire" : action == 1 ? "weapon swap" : "gloo"));
                    gloo.CancelAim();
                }
            }
            ExecuteEvents.Execute<IPointerDownHandler>(touch.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            var other = new PointerEventData(EventSystem.current) { pointerId = 42,
                button = PointerEventData.InputButton.Left, position = pointer.position };
            ExecuteEvents.Execute<IPointerUpHandler>(touch.gameObject, other, ExecuteEvents.pointerUpHandler);
            Check(tactical.GrenadeAiming && (int)Read(tactical, "fragGrenades") == grenadeCount,
                "Another touch cannot release the owning grenade press");
            ExecuteEvents.Execute<IPointerExitHandler>(touch.gameObject, pointer, ExecuteEvents.pointerExitHandler);
            ExecuteEvents.Execute<IPointerUpHandler>(touch.gameObject, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute<IPointerClickHandler>(touch.gameObject, pointer, ExecuteEvents.pointerClickHandler);
            Check(!tactical.GrenadeAiming && (int)Read(tactical, "fragGrenades") == grenadeCount,
                "Pointer exit revokes grenade release and stale click ownership");

            // StandaloneInputModule dispatches this same PointerUp shape for
            // TouchPhase.Canceled even though the position is still inside.
            ExecuteEvents.Execute(touch.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            Require(tactical.GrenadeAiming, "GRENADE_CANCEL_TEST_PRESS_NOT_ACCEPTED");
            pointer.pointerCurrentRaycast = default;
            ExecuteEvents.Execute(touch.gameObject, pointer, ExecuteEvents.pointerUpHandler);
            Check(!tactical.GrenadeAiming && !trajectory.Visible && (int)Read(tactical, "fragGrenades") == grenadeCount,
                "Canceled Android touch on the button cannot spend a grenade");
        }

    }
}
#endif
