using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    /// <summary>
    /// Shared bot gunfire presentation. Actual spent rounds can emit inside
    /// the encounter band; remote offscreen combat stays math-only.
    /// Up to thirty-two prewarmed muzzle/tracer slots and twelve independent ballistic
    /// casing slots shared by the match; no per-bot renderer or Update.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisRivalGunfireVfx : MonoBehaviour
    {
        private const int MaximumSlots = 32;
        private const int MaximumCasingSlots = 12;
        private sealed class Slot
        {
            internal LineRenderer tracer;
            internal Renderer flash;
            internal Transform flashPose;
            internal Light burst;
            internal Vector3 origin, end;
            internal float shotAt, tracerUntil, flashUntil;
        }

        private sealed class CasingSlot
        {
            internal Renderer renderer;
            internal Transform pose;
            internal Vector3 velocity, spin;
            internal float until, groundY;
            // Pump and bolt actions eject after cycling, not on the muzzle flash.
            // This deadline belongs to the casing slot, not a new coroutine.
            internal float ejectAt;
            internal bool grounded, queued, groundContactPlayed, hasGround;
            // Preserve the real shooter until the bolt/pump actually cycles.
            internal Transform shooter;
            internal AarisOfflineRival rival;
            internal float portReach, sideSpeed, upSpeed, backSpeed;
        }

        private Slot[] slots = System.Array.Empty<Slot>();
        private CasingSlot[] casings = System.Array.Empty<CasingSlot>();
        private Material glowMaterial, brassMaterial, shotgunMaterial;
        private Transform observer;
        private AarisThirdPersonPlayer observerMotor;
        private int nextSlot, nextCasingSlot;
        // One bit per prewarmed slot (at most 32). A delayed or grounded
        // casing can outlive every flash and tracer in the other ring.
        private uint liveShots, liveCasings;
        private bool prewarmed, prewarmStarted, prewarmComplete;
        internal bool Prewarmed => prewarmComplete;
        // Physical bot gunfire is rare: no empty pooled-VFX Update or native
        // component dispatch is needed between nearby encounters.
        private void Awake() { enabled = false; }
        // Separate visual PRNG: casing variety must not perturb AI decisions.
        private uint casingVariation = 0x9E3779B9u;

        private float NextCasingVariation()
        {
            casingVariation = unchecked(casingVariation * 1664525u + 1013904223u);
            return (casingVariation & 0x00FFFFFFu) * (1f / 16777216f);
        }

        private static Vector3 EjectionPort(Transform shooter, float reach)
        {
            return shooter.position + Vector3.up * 1.32f +
                shooter.forward * reach + shooter.right * .18f;
        }

        // Called once per actual shell, never every frame. Pump/bolt firearms
        // sample the owner's live port at ejection, not at the earlier shot.
        private void BeginCasingFlight(CasingSlot casing)
        {
            Transform shooter = casing.shooter;
            Vector3 port = casing.pose.position; // Last known point if bot died.
            if (shooter != null)
            {
                port = EjectionPort(shooter, casing.portReach);
                if (casing.rival != null &&
                    casing.rival.TryGetHeldGunEjectionPort(out Vector3 heldPort))
                    port = heldPort;
                casing.pose.position = port;
                casing.pose.rotation = shooter.rotation *
                    Quaternion.Euler(90f, 0f, 0f);
                casing.velocity = shooter.right * casing.sideSpeed +
                    Vector3.up * casing.upSpeed -
                    shooter.forward * casing.backSpeed;
            }
            casing.hasGround = AarisEquippedGun.TryFindCasingGround(port, shooter,
                out RaycastHit ground);
            if (casing.hasGround)
                casing.groundY = ground.point.y + .012f;
            else casing.groundY = shooter != null
                ? shooter.position.y + .012f : port.y - 1.25f;
            casing.groundY = Mathf.Min(casing.groundY, port.y - .07f);
            casing.grounded = false;
            casing.groundContactPlayed = false;
        }

        internal void Bind(Transform player)
        {
            observer = player;
            // Cache once; never search for the player component while firing.
            observerMotor = player != null
                ? player.GetComponent<AarisThirdPersonPlayer>() : null;
            if (prewarmed || player == null) return;
            if (prewarmStarted) return;
            prewarmStarted = true;
            // Allocate once on the main thread. These are visual rings only.
            // Slow devices reuse the oldest effect sooner at saturation.
            bool compact = AarisMobileStreamingFrameGate.IsConstrainedDevice();
            slots = new Slot[compact ? 8 : MaximumSlots];
            casings = new CasingSlot[compact ? 4 : MaximumCasingSlots];
#if UNITY_ANDROID && !UNITY_EDITOR
            StartCoroutine(PrewarmAcrossFrames());
#else
            // Keep existing native QA's immediate construction/Emit contract.
            if (PrepareSharedMaterials())
            {
                for (int i = 0; i < slots.Length; i++) slots[i] = CreateSlot();
                for (int i = 0; i < casings.Length; i++) casings[i] = CreateCasingSlot();
                prewarmed = true;
            }
            prewarmComplete = true;
#endif
        }

        private bool PrepareSharedMaterials()
        {
            // Both shell categories must be resident before the first fight.
            // No lazy object/material creation is permitted in Emit.
            glowMaterial = AarisEquippedGun.SharedGunfireGlowMaterial();
            brassMaterial = AarisEquippedGun.SharedCasingWarmupMaterial(false);
            shotgunMaterial = AarisEquippedGun.SharedCasingWarmupMaterial(true);
            return glowMaterial != null && brassMaterial != null && shotgunMaterial != null;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator PrewarmAcrossFrames()
        {
            yield return null;
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.VisualIn, true)) yield return null;
            long startedAt = AarisMobileStreamingFrameGate.Timestamp();
            bool materialsReady = PrepareSharedMaterials();
            AarisMobileStreamingFrameGate.RecordMeasuredWork(
                AarisMobileStreamingFrameGate.Work.VisualIn, startedAt);
            // Optional VFX failure cannot stall the authoritative match.
            if (!materialsReady) { prewarmComplete = true; yield break; }
            yield return null;
            for (int i = 0; i < slots.Length; i++)
            {
                while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, true)) yield return null;
                startedAt = AarisMobileStreamingFrameGate.Timestamp();
                slots[i] = CreateSlot();
                AarisMobileStreamingFrameGate.RecordMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, startedAt);
                yield return null;
            }
            for (int i = 0; i < casings.Length; i++)
            {
                while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, true)) yield return null;
                startedAt = AarisMobileStreamingFrameGate.Timestamp();
                casings[i] = CreateCasingSlot();
                AarisMobileStreamingFrameGate.RecordMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, startedAt);
                yield return null;
            }
            prewarmed = true;
            prewarmComplete = true;
        }
#endif

        // Damage and ammo are resolved by the director. Cull only optional
        // presentation when the full shot lies outside the camera frustum.
        // Reject shared exterior half-planes; never hide a crossing shot.
        private bool ShotCompletelyOffscreen(Vector3 from, Vector3 to)
        {
            Camera camera = observerMotor != null ? observerMotor.AimCamera : null;
            if (camera == null || !camera.isActiveAndEnabled) return false;
            Vector3 a = camera.WorldToViewportPoint(from);
            Vector3 b = camera.WorldToViewportPoint(to);
            if (a.z <= 0f && b.z <= 0f) return true;
            if (a.z <= 0f || b.z <= 0f) return false;
            const float pad = 0.18f;
            return (a.x < -pad && b.x < -pad) ||
                   (a.x > 1f + pad && b.x > 1f + pad) ||
                   (a.y < -pad && b.y < -pad) ||
                   (a.y > 1f + pad && b.y > 1f + pad);
        }

        private static bool PathNearObserver(Vector3 from, Vector3 to, Vector3 observerPoint)
        {
            // Shots up to 180m retain readable direction. A genuine incoming
            // segment crossing within 35m is also admitted even when its
            // shooter is outside that radius; never extend a stopped bullet.
            if ((from - observerPoint).sqrMagnitude <= 180f * 180f) return true;
            Vector3 path = to - from;
            float lengthSquared = path.sqrMagnitude;
            if (lengthSquared < .0001f) return false;
            float t = Mathf.Clamp01(Vector3.Dot(observerPoint - from, path) / lengthSquared);
            return (from + path * t - observerPoint).sqrMagnitude <= 35f * 35f;
        }

        private static bool Finite(Vector3 point) =>
            !float.IsNaN(point.x) && !float.IsNaN(point.y) && !float.IsNaN(point.z) &&
            !float.IsInfinity(point.x) && !float.IsInfinity(point.y) && !float.IsInfinity(point.z);

        private Slot CreateSlot()
        {
            var slot = new Slot();
            GameObject tracer = new GameObject("Aaris Bot Reused Tracer");
            tracer.transform.SetParent(transform, false);
            slot.tracer = tracer.AddComponent<LineRenderer>();
            slot.tracer.useWorldSpace = true;
            slot.tracer.positionCount = 2;
            slot.tracer.widthMultiplier = .008f;
            slot.tracer.alignment = LineAlignment.View;
            slot.tracer.startColor = new Color(1f, .93f, .63f, .84f);
            slot.tracer.endColor = new Color(1f, .58f, .16f, .12f);
            slot.tracer.sharedMaterial = glowMaterial;
            slot.tracer.shadowCastingMode = ShadowCastingMode.Off;
            slot.tracer.receiveShadows = false;
            slot.tracer.enabled = false;

            var flash = new GameObject("Aaris Bot Reused Tapered Barrel Fire",
                typeof(MeshFilter), typeof(MeshRenderer));
            flash.transform.SetParent(transform, false);
            flash.GetComponent<MeshFilter>().sharedMesh =
                AarisEquippedGun.SharedMuzzleFlameMesh();
            slot.flashPose = flash.transform;
            slot.flash = flash.GetComponent<MeshRenderer>();
            slot.flash.sharedMaterial = glowMaterial;
            slot.flash.shadowCastingMode = ShadowCastingMode.Off;
            slot.flash.receiveShadows = false;
            slot.flash.enabled = false;
            // Keep the pooled emissive flash/tracer on every pipeline. A real
            // Point Light is useful only if the active URP asset renders
            // additional lights; otherwise it is invisible native/culling work.
            if (AarisMobileRuntime.CanRenderAdditionalLights())
            {
                var light = new GameObject("Aaris Pooled Bot Barrel Light");
                light.transform.SetParent(slot.flashPose, false);
                slot.burst = light.AddComponent<Light>();
                slot.burst.type = LightType.Point;
                slot.burst.color = new Color(1f, .60f, .25f);
                slot.burst.range = 2.3f;
                slot.burst.intensity = 1.2f;
                slot.burst.shadows = LightShadows.None;
                slot.burst.enabled = false;
            }
            return slot;
        }

        private CasingSlot CreateCasingSlot()
        {
            // Construct once during Bind, never on an actual nearby shot.
            // A casing carries no Rigidbody, collider or separate Update.
            var casing = new GameObject("Aaris Bot Reused Independent Ejected Casing",
                typeof(MeshFilter), typeof(MeshRenderer));
            casing.GetComponent<MeshFilter>().sharedMesh =
                AarisEquippedGun.SharedCasingMesh();
            casing.transform.SetParent(transform, false);
            var slot = new CasingSlot
            {
                pose = casing.transform,
                renderer = casing.GetComponent<MeshRenderer>()
            };
            slot.renderer.sharedMaterial = brassMaterial;
            slot.renderer.shadowCastingMode = ShadowCastingMode.Off;
            slot.renderer.receiveShadows = false;
            slot.renderer.enabled = false;
            return slot;
        }

        internal void Emit(Transform shooter, Vector3 target, bool shotgun)
        {
            // Preserve the old entry point for PlayMode fixtures and legacy callers.
            EmitWithBarrel(shooter, target, shotgun, .52f, .22f);
        }

        private void EmitWithBarrel(Transform shooter, Vector3 target,
            bool shotgun, float barrelReach, float portReach,
            bool delayedCasing = false)
        {
            if (!prewarmed || observer == null || shooter == null || Time.timeScale <= 0f)
                return;
            Vector3 from = shooter.position + Vector3.up * 1.29f +
                shooter.forward * barrelReach;
            // Read the fitted receiver once per real shot. Synthetic origins
            // remain for unloaded presentation and the lightweight QA proxy.
            shooter.TryGetComponent(out AarisOfflineRival rival);
            if (rival != null && rival.TryGetHeldGunMuzzle(out Vector3 heldMuzzle))
                from = heldMuzzle;
            if (!Finite(from) || !Finite(target)) return;
            float length = (target - from).magnitude;
            if (length < .18f || !PathNearObserver(from, target, observer.position) ||
                ShotCompletelyOffscreen(from, target)) return;
            int index = nextSlot++ % slots.Length;
            Slot slot = slots[index];
            // Saturation reuses the oldest ring slot. Rendering never waits,
            // expands the pool, or changes the authoritative hit/damage.
            float now = Time.time;
            slot.origin = from;
            // Complete the streak at the intended hit, not a 50m cutoff.
            slot.end = target;
            slot.shotAt = now;
            // One slow mobile frame must not swallow a nearby bot streak.
            // The physical shot and damage still resolve immediately.
            float frameFloor = Mathf.Clamp(Time.smoothDeltaTime * 1.3f,
                .055f, .12f);
            slot.tracerUntil = now +
                Mathf.Clamp(Mathf.Max(length / 1250f, frameFloor), .055f, .21f);
            slot.flashUntil = now + .045f;
            slot.tracer.SetPosition(0, from);
            slot.tracer.SetPosition(1, Vector3.MoveTowards(from, slot.end, 1.65f));
            slot.tracer.enabled = true;
            slot.flashPose.position = from;
            slot.flashPose.rotation = Quaternion.LookRotation(target - from, Vector3.up);
            slot.flashPose.localScale = shotgun
                ? new Vector3(.22f, .13f, .30f)
                : new Vector3(.15f, .09f, .24f);
            slot.flash.enabled = true;
            liveShots |= 1u << index;
            // At most two shadowless bot bursts, only close to the observer.
            if (slot.burst != null)
            {
                bool nearby = (from - observer.position).sqrMagnitude <= 18f * 18f;
                int activeBursts = 0;
                if (nearby)
                    for (int i = 0; i < slots.Length && activeBursts < 2; i++)
                        if ((liveShots & (1u << i)) != 0 && slots[i] != slot &&
                            slots[i].burst != null && slots[i].burst.enabled) activeBursts++;
                slot.burst.enabled = nearby && activeBursts < 2;
            }

            // The next short muzzle/tracer slot must never erase an earlier
            // falling shell. Casings own a separately bounded ring pool.
            int casingIndex = nextCasingSlot++ % casings.Length;
            CasingSlot casing = casings[casingIndex];
            casing.renderer.sharedMaterial = shotgun ? shotgunMaterial : brassMaterial;
            casing.shooter = shooter;
            casing.rival = rival;
            casing.portReach = portReach;
            casing.pose.position = EjectionPort(shooter, portReach);
            if (rival != null && rival.TryGetHeldGunEjectionPort(out Vector3 heldPort))
                casing.pose.position = heldPort;
            casing.pose.rotation = shooter.rotation * Quaternion.Euler(90f, 0f, 0f);
            casing.pose.localScale = shotgun
                ? new Vector3(.008f, .023f, .008f)
                : new Vector3(.006f, .015f, .006f);
            casing.sideSpeed = 2.05f + NextCasingVariation() * .65f;
            casing.upSpeed = 1.35f + NextCasingVariation() * .55f;
            casing.backSpeed = .12f + NextCasingVariation() * .30f;
            casing.velocity = shooter.right * casing.sideSpeed +
                Vector3.up * casing.upSpeed - shooter.forward * casing.backSpeed;
            casing.spin = new Vector3(
                480f + NextCasingVariation() * 190f,
                830f + NextCasingVariation() * 310f,
                540f + NextCasingVariation() * 230f);
            casing.grounded = false;
            // Exactly one ground probe per shell. For delayed bolt/pump guns
            // defer that probe to the real ejection frame after the bot moves.
            if (!delayedCasing) BeginCasingFlight(casing);
            casing.until = now + .85f;
            casing.queued = false;
            casing.renderer.enabled = true;
            liveCasings |= 1u << casingIndex;
            // Wake the single pooled VFX driver only after an accepted
            // physical shot. Deferred bolt/pump ejection keeps it awake.
            enabled = true;
        }

        // Weapon-specific bot presentation, while retaining the legacy Emit
        // entry point used by existing PlayMode fixtures. All six combat
        // classes share the two prewarmed visual rings; the
        // source of damage still remains the director's authoritative ray.
        internal void EmitForGun(Transform shooter, Vector3 target,
            AarisWeaponSpec gun)
        {
            if (gun == null) return;
            int before = nextSlot;
            // A compact pistol and a long sniper cannot share a muzzle origin.
            // Clamp the authored metre length for imperfect imported FBX pivots.
            // Director PhysX damage and targeting remain authoritative.
            float barrelReach = Mathf.Clamp(
                gun.presentationLengthMetres * .60f, .27f, .78f);
            float portReach = Mathf.Clamp(
                gun.presentationLengthMetres * .25f, .075f, .34f);
            float delay = gun.category == "Shotgun" ? .31f :
                gun.category == "Sniper" ? .29f : 0f;
            EmitWithBarrel(shooter, target, gun.category == "Shotgun",
                barrelReach, portReach, delay > 0f);
            if (nextSlot == before) return; // Out of range, paused or invalid.

            Slot flash = slots[(nextSlot - 1) % slots.Length];
            CasingSlot casing = casings[(nextCasingSlot - 1) % casings.Length];
            if (flash == null || casing == null) return;
            float scale = gun.category == "Pistol" ? .63f :
                gun.category == "SMG" ? .79f :
                gun.category == "Sniper" ? 1.25f :
                gun.category == "DMR" ? 1.08f :
                gun.id == "BattleRifle" ? 1.14f : 1f;
            // Scale the shared tapered flame without creating a material or
            // extra Light. Distinct low-profile pistol and bright sniper shots.
            // Bot rounds use the same fine-calibre streak profile as the player.
            // Slots are reused, so reset width on every accepted different gun.
            flash.tracer.widthMultiplier = gun.category == "Pistol" ? .007f :
                gun.category == "SMG" ? .008f :
                gun.category == "Sniper" ? .011f :
                gun.category == "Shotgun" ? .010f :
                gun.category == "DMR" ? .0095f :
                gun.id == "BattleRifle" ? .0105f : .009f;
            flash.flashPose.localScale *= scale;
            if (flash.burst != null) flash.burst.intensity = 1.2f * scale;
            if (gun.category == "Pistol") casing.pose.localScale *= .76f;
            else if (gun.category == "SMG") casing.pose.localScale *= .88f;
            else if (gun.category == "Sniper") casing.pose.localScale *= 1.18f;

            if (delay <= 0f) return;
            casing.ejectAt = Time.time + delay;
            casing.until += delay;
            casing.queued = true;
            casing.renderer.enabled = false;
        }

        private void Update()
        {
            float now = Time.time;
            // Match player casings: 10-15 FPS Android frames still advance
            // the metal shell through real elapsed time, with a hitch cap.
            float dt = Mathf.Min(Time.deltaTime, .12f);
            bool anyLiveEffect = false;
            for (int i = 0; i < slots.Length; i++)
            {
                if (liveShots == 0) break;
                uint bit = 1u << i;
                if ((liveShots & bit) == 0) continue;
                Slot slot = slots[i];
                if (slot.flash.enabled && now >= slot.flashUntil)
                {
                    slot.flash.enabled = false;
                    if (slot.burst != null) slot.burst.enabled = false;
                }
                if (slot.tracer.enabled)
                {
                    if (now >= slot.tracerUntil) slot.tracer.enabled = false;
                    else
                    {
                        float head = Mathf.Clamp01((now - slot.shotAt +
                            Mathf.Clamp(dt, .001f, .016f)) /
                            Mathf.Max(.001f, slot.tracerUntil - slot.shotAt));
                        Vector3 segment = slot.end - slot.origin;
                        float metres = segment.magnitude;
                        float tail = Mathf.Max(0f, head - 1.65f / Mathf.Max(.01f, metres));
                        slot.tracer.SetPosition(0, slot.origin + segment * tail);
                        slot.tracer.SetPosition(1, slot.origin + segment * head);
                    }
                }
                if (slot.flash.enabled || slot.tracer.enabled ||
                    (slot.burst != null && slot.burst.enabled))
                    anyLiveEffect = true;
                else
                    liveShots &= ~bit;
            }
            for (int i = 0; i < casings.Length; i++)
            {
                uint bit = 1u << i;
                if ((liveCasings & bit) == 0) continue;
                CasingSlot casing = casings[i];
                if (casing != null && casing.queued && now >= casing.ejectAt)
                {
                    casing.queued = false;
                    BeginCasingFlight(casing);
                    casing.renderer.enabled = true;
                }
                // A shotgun or sniper shell waits for its authored pump/bolt
                // delay while hidden; sleeping here would lose its ejection.
                if (casing != null && casing.queued) anyLiveEffect = true;
                if (casing == null || !casing.renderer.enabled) continue;
                if (now >= casing.until)
                {
                    casing.renderer.enabled = false;
                    liveCasings &= ~bit;
                    continue;
                }
                anyLiveEffect = true; // Keep grounded casings until their expiry.
                if (casing.grounded) continue;
                casing.velocity += Physics.gravity * dt;
                Vector3 next = casing.pose.position + casing.velocity * dt;
                if (next.y <= casing.groundY && casing.velocity.y < 0f)
                {
                    next.y = casing.groundY;
                    if (!casing.groundContactPlayed)
                    {
                        casing.groundContactPlayed = true;
                        if (casing.hasGround)
                            AarisAudioDirector.ShellGroundContact(next, -casing.velocity.y);
                    }
                    casing.velocity = new Vector3(
                        casing.velocity.x * .58f,
                        -casing.velocity.y * .28f,
                        casing.velocity.z * .58f);
                    casing.spin *= .45f;
                    if (casing.velocity.y < .5f) casing.grounded = true;
                }
                casing.pose.position = next;
                casing.pose.Rotate(casing.spin * dt, Space.World);
            }
            // Zero bot presentation work between firefights. The next Emit
            // reenables this component without recreating the pooled renderers.
            if (!anyLiveEffect) enabled = false;
        }

        private void OnDisable()
        {
            for (int i = 0; i < slots.Length; i++)
            {
                if ((liveShots & (1u << i)) == 0) continue;
                Slot slot = slots[i];
                slot.tracer.enabled = false;
                slot.flash.enabled = false;
                if (slot.burst != null) slot.burst.enabled = false;
            }
            for (int i = 0; i < casings.Length; i++)
            {
                CasingSlot slot = casings[i];
                if (slot == null) continue;
                if ((liveCasings & (1u << i)) != 0) slot.renderer.enabled = false;
                slot.queued = false;
                slot.shooter = null;
            }
            liveShots = liveCasings = 0;
        }
    }
}
