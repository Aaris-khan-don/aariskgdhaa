using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>Local offline grenade with deterministic fuse and line-of-sight explosion.</summary>
    [DisallowMultipleComponent]
    public sealed class AarisOfflineFragGrenade : MonoBehaviour
    {
        public const float DefaultFuseSeconds = 3f;
        public const float LaunchDamping = .1f;
        public const float PhysicalRadius = .13f;
        [SerializeField, Min(0.1f)] private float fuseSeconds = DefaultFuseSeconds;
        [SerializeField, Min(0.1f)] private float blastRadius = 5.0f;
        [SerializeField, Min(0f)] private float centerDamage = 135f;
        [SerializeField] private LayerMask damageMask = ~0;

        private static Material grenadeMaterial, oliveShell, oliveLight, darkMetal;
        private static bool grenadeFinishesLoaded;
        private static PhysicsMaterial bounceMaterial;
        private static GameObject cachedGrenadePrefab;
        private static bool grenadePrefabLookupComplete;
#if UNITY_ANDROID && !UNITY_EDITOR
        // The maximum active inventory is 10, but keeping six inactive
        // physics/visual roots bounds native memory without per-throw churn.
        private const int MaxPooledGrenades = 6;
        private static readonly Stack<AarisOfflineFragGrenade> idleGrenades =
            new Stack<AarisOfflineFragGrenade>(MaxPooledGrenades);

        private static float poolingAllowedAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetPoolForPlaySession()
        {
            idleGrenades.Clear();
            poolingAllowedAt = 0f;
        }

        // Called from the central Android low-memory Update, not from the
        // system notification. Active grenade bodies are never in this stack.
        internal static int ReleaseInactivePooledGrenades()
        {
            poolingAllowedAt = Time.unscaledTime + 60f;
            int released = 0;
            while (idleGrenades.Count > 0)
            {
                AarisOfflineFragGrenade inactive = idleGrenades.Pop();
                if (inactive == null || inactive.gameObject.activeInHierarchy) continue;
                UnityEngine.Object.Destroy(inactive.gameObject);
                released++;
            }
            return released;
        }

        internal static IEnumerator PrewarmGrenadeAssets()
        {
            // This is optional. An immediate throw still uses the original
            // synchronous fallback, preserving gameplay availability.
            yield return new WaitForSecondsRealtime(2f);
            if (!grenadePrefabLookupComplete)
            {
                ResourceRequest model;
                while ((model = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
                           "AarisCombat/FragGrenade")) == null)
                    yield return null;
                yield return model;
                if (!grenadePrefabLookupComplete)
                {
                    cachedGrenadePrefab = model.asset as GameObject;
                    grenadePrefabLookupComplete = true;
                }
            }
            if (cachedGrenadePrefab == null || grenadeFinishesLoaded) yield break;
            ResourceRequest shell;
            while ((shell = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Material>(
                       "AarisCombat/Materials/FragGrenade-OliveShell")) == null)
                yield return null;
            yield return shell;
            yield return null;
            ResourceRequest light;
            while ((light = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Material>(
                       "AarisCombat/Materials/FragGrenade-OliveLight")) == null)
                yield return null;
            yield return light;
            yield return null;
            ResourceRequest metal;
            while ((metal = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Material>(
                       "AarisCombat/Materials/FragGrenade-DarkMetal")) == null)
                yield return null;
            yield return metal;
            if (!grenadeFinishesLoaded)
            {
                oliveShell = shell.asset as Material;
                oliveLight = light.asset as Material;
                darkMetal = metal.asset as Material;
                grenadeFinishesLoaded = true;
            }
        }
#endif
        private readonly Collider[] overlaps = new Collider[96];
        private RaycastHit[] rays = new RaycastHit[48];
        private readonly Dictionary<IAarisDamageable, (float amount, Collider collider)> blastTargets =
            new Dictionary<IAarisDamageable, (float amount, Collider collider)>(96);
        private readonly List<MonoBehaviour> damageableScratch = new List<MonoBehaviour>(8);
        private Rigidbody body;
        private Collider grenadeBodyCollider;
        private CharacterController ignoredThrower;
        private GameObject owner;
        // Retain the world index for this flight even if the thrower dies
        // before the fuse ends. Resolve once, never for each exposed limb.
        private AarisNearbyColliders blastCover;
        private float detonateAt, nextFuseTick, lastBounceAudio = -10f;
        private bool armed, detonated;

        public static AarisOfflineFragGrenade Throw(Vector3 origin, Vector3 velocity, GameObject thrower)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Reuse the entire original Rigidbody, collider and imported
            // visual. No Create/Instantiate/Destroy on a warmed pool hit.
            while (idleGrenades.Count > 0)
            {
                AarisOfflineFragGrenade reused = idleGrenades.Pop();
                if (reused == null || reused.body == null) continue;
                reused.transform.SetPositionAndRotation(origin, Quaternion.identity);
                reused.body.isKinematic = false;
                reused.gameObject.SetActive(true);
                reused.Launch(reused.body, velocity, thrower);
                reused.body.WakeUp();
                return reused;
            }
#endif
            var grenade = new GameObject("Aaris_FragGrenade");
            grenade.transform.position = origin;
            var sphere = grenade.AddComponent<SphereCollider>();
            sphere.radius = PhysicalRadius;
            if (bounceMaterial == null)
                bounceMaterial = new PhysicsMaterial("AarisFrag_Bounce")
                {
                    dynamicFriction = 0.43f,
                    staticFriction = 0.62f,
                    bounciness = 0.33f,
                    bounceCombine = PhysicsMaterialCombine.Maximum
                };
            sphere.sharedMaterial = bounceMaterial;
            if (!grenadePrefabLookupComplete)
            {
                cachedGrenadePrefab = Resources.Load<GameObject>("AarisCombat/FragGrenade");
                grenadePrefabLookupComplete = true;
            }
            GameObject imported = cachedGrenadePrefab;
            GameObject visual = imported != null
                ? Instantiate(imported, grenade.transform, false)
                : GameObject.CreatePrimitive(PrimitiveType.Sphere);
            visual.name = "LocalGrenadeModel";
            visual.transform.SetParent(grenade.transform, false);
            if (imported == null) visual.transform.localScale = Vector3.one * 0.25f;
            // Destroy is deferred until end-of-frame. Immediately disable imported
            // visual colliders so only the physics sphere can bounce on the first step.
            foreach (var collider in visual.GetComponentsInChildren<Collider>(true))
            {
                collider.enabled = false;
                Destroy(collider);
            }
            if (grenadeMaterial == null)
            {
                Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
                if (shader == null) shader = AarisShaderCache.Find("Standard");
                grenadeMaterial = new Material(shader);
                grenadeMaterial.color = new Color(0.16f, 0.25f, 0.17f);
            }
            // Preserve authored shell and metal finishes; do not flatten all slots.
            if (imported != null && !grenadeFinishesLoaded)
            {
                oliveShell = Resources.Load<Material>("AarisCombat/Materials/FragGrenade-OliveShell");
                oliveLight = Resources.Load<Material>("AarisCombat/Materials/FragGrenade-OliveLight");
                darkMetal = Resources.Load<Material>("AarisCombat/Materials/FragGrenade-DarkMetal");
                grenadeFinishesLoaded = true;
            }
            foreach (var renderer in visual.GetComponentsInChildren<Renderer>(true))
            {
                var slots = renderer.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                    slots[i] = imported != null ? ResolveGrenadeFinish(slots[i]) : grenadeMaterial;
                renderer.sharedMaterials = slots;
            }
            var rigidbody = grenade.AddComponent<Rigidbody>();
            rigidbody.mass = 0.38f;
            rigidbody.linearDamping = LaunchDamping;
            rigidbody.angularDamping = 0.55f;
            rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            var script = grenade.AddComponent<AarisOfflineFragGrenade>();
            script.Launch(rigidbody, velocity, thrower);
            return script;
        }

        private static bool IsUrpFinish(Material material) =>
            material != null && material.shader != null &&
            material.shader.name.StartsWith("Universal Render Pipeline/", System.StringComparison.Ordinal);

        private static Material ResolveGrenadeFinish(Material authored)
        {
            Material saved = null;
            if (authored != null)
            {
                switch (authored.name)
                {
                    case "OliveShell": case "FragGrenade-OliveShell": saved = oliveShell; break;
                    case "OliveLight": case "FragGrenade-OliveLight": saved = oliveLight; break;
                    case "DarkMetal": case "FragGrenade-DarkMetal": saved = darkMetal; break;
                }
            }
            if (IsUrpFinish(saved)) return saved;
            return IsUrpFinish(authored) ? authored : grenadeMaterial;
        }

        private void Launch(Rigidbody rigidbody, Vector3 velocity, GameObject thrower)
        {
            ClearIgnoredThrower();
            body = rigidbody;
            owner = thrower;
            AarisThirdPersonPlayer throwerMotor = owner != null
                ? owner.GetComponent<AarisThirdPersonPlayer>() : null;
            blastCover = throwerMotor != null ? throwerMotor.CombatCover : null;
            if (blastCover == null)
                blastCover = FindFirstObjectByType<AarisNearbyColliders>();
            detonateAt = Time.time + fuseSeconds;
            nextFuseTick = Time.time + .35f;
            lastBounceAudio = -10f;
            detonated = false;
            armed = true;
            body.linearVelocity = velocity;
            body.angularVelocity = new Vector3(4f, 6f, 2f);
            AarisAudioDirector.GrenadeThrow(transform.position);
            if (owner != null)
            {
                var playerCapsule = owner.GetComponent<CharacterController>();
                if (grenadeBodyCollider == null) grenadeBodyCollider = GetComponent<Collider>();
                var grenadeCollider = grenadeBodyCollider;
                if (playerCapsule != null && playerCapsule.enabled && playerCapsule.gameObject.activeInHierarchy &&
                    grenadeCollider != null && grenadeCollider.enabled)
                {
                    Physics.IgnoreCollision(grenadeCollider, playerCapsule, true);
                    ignoredThrower = playerCapsule;
                }
            }
        }

        private void ClearIgnoredThrower()
        {
            // Do not retain a previous thrower's collider across pool reuse,
            // nor rely on PhysX's disable/enable handling of ignored pairs.
            if (ignoredThrower != null && ignoredThrower.enabled && ignoredThrower.gameObject.activeInHierarchy &&
                grenadeBodyCollider != null && grenadeBodyCollider.enabled &&
                grenadeBodyCollider.gameObject.activeInHierarchy)
                Physics.IgnoreCollision(grenadeBodyCollider, ignoredThrower, false);
            ignoredThrower = null;
        }

        private void Update()
        {
            if (!armed || detonated) return;
            float now = Time.time;
            if (now >= detonateAt) { Detonate(); return; }
            if (now >= nextFuseTick)
            {
                AarisAudioDirector.GrenadeTick(transform.position);
                // Accelerate near detonation; don't emit a catch-up burst
                // after a hitch. Pool reuse resets the deadline in Launch.
                nextFuseTick = now + (detonateAt - now <= 1f ? .18f : .42f);
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (!armed || detonated || Time.time - lastBounceAudio < 0.16f) return;
            // A resting contact must not mute the next real impact. Use the
            // velocity into the surface, not the speed sliding along it.
            if (collision.contactCount == 0) return;
            ContactPoint contact = collision.GetContact(0);
            float impact = Mathf.Abs(Vector3.Dot(collision.relativeVelocity, contact.normal));
            if (impact <= 1.3f) return;
            lastBounceAudio = Time.time;
            AarisAudioDirector.GrenadeBounce(contact.point, impact);
        }

        private void Detonate()
        {
            detonated = true;
            armed = false;
            Vector3 blast = transform.position;
            // Cosmetic propagation never delays or changes authoritative damage.
            float foliageRadius = Mathf.Min(24f, Mathf.Max(8f, blastRadius));
            AarisFoliageReactions.NotifyExplosion(blast, foliageRadius);
            int count = Physics.OverlapSphereNonAlloc(blast, blastRadius,
                overlaps, damageMask, QueryTriggerInteraction.Ignore);
            Collider[] candidates = overlaps;
            // A dense cluster of house, foliage or player colliders can fill the
            // unsorted NonAlloc array. Never drop the entire explosion or damage an
            // arbitrary subset: allocate a full query only on this rare overflow.
            if (count >= overlaps.Length)
            {
                candidates = Physics.OverlapSphere(blast, blastRadius,
                    damageMask, QueryTriggerInteraction.Ignore);
                count = candidates.Length;
            }
            blastTargets.Clear();
            for (int i = 0; i < count; i++)
            {
                var collider = candidates[i];
                if (collider == null || collider.transform.IsChildOf(transform)) continue;
                // The all-layer mask also sees the movement controller. Its
                // registered query body owns current-pose overlap admission;
                // the canonical controller still owns damage distance.
                if (AarisRivalHitReceiver.IsActiveSourceCollider(collider)) continue;
                IAarisDamageable target = FindDamageable(collider);
                if (target == null) continue;
                var targetComponent = target as Component;
                if (targetComponent == null) continue;
                Collider exposure = collider;
                if (AarisRivalHitReceiver.TryGetCanonicalSource(collider, out CharacterController source))
                    exposure = source;
                // Unlike the CCT's native query actor, ClosestPoint follows its
                // current logical pose. Preserve that original damage surface.
                Vector3 near = exposure.ClosestPoint(blast);
                Vector3 delta = near - blast;
                float distance = delta.magnitude;
                if (distance > blastRadius) continue;
                float t = Mathf.Clamp01(distance / blastRadius);
                float amount = centerDamage * (1f - t * t);
                if (amount <= 0.05f) continue;
                // Overlap order is not a gameplay rule. Use the strongest exposed
                // collider per damageable, not whichever limb was returned first.
                if (blastTargets.TryGetValue(target, out var previous) &&
                    (amount < previous.amount || (amount == previous.amount &&
                        collider.GetInstanceID() >= previous.collider.GetInstanceID()))) continue;
                if (!HasBlastLineOfSight(blast, near, targetComponent.transform)) continue;
                blastTargets[target] = (amount, collider);
            }
            // Snapshot exposure before applying any damage: destroying cover during
            // notification must not change who was exposed to this same explosion.
            foreach (var entry in blastTargets)
            {
                if ((entry.Key as Component) == null) continue;
                Collider collider = entry.Value.collider;
                var rb = collider != null ? collider.attachedRigidbody : null;
                if (entry.Key is AarisOfflineHealth playerHealth)
                    playerHealth.ApplyExplosionDamage(entry.Value.amount, owner, blast);
                else entry.Key.ApplyDamage(entry.Value.amount, owner);
                if (rb != null && !rb.isKinematic)
                    rb.AddExplosionForce(340f, blast, blastRadius, 0.25f, ForceMode.Impulse);
            }
            // No retained victim/rigidbody references while waiting in pool.
            blastTargets.Clear();
            damageableScratch.Clear();
            System.Array.Clear(overlaps, 0, overlaps.Length);
            ClearIgnoredThrower();
            owner = null;
            blastCover = null;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Time.unscaledTime >= poolingAllowedAt &&
                idleGrenades.Count < MaxPooledGrenades)
            {
                // Return the whole initialized visual+physics hierarchy.
                // IgnoreCollision is re-applied in Launch after reactivation.
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.isKinematic = true;
                gameObject.SetActive(false);
                idleGrenades.Push(this);
                return;
            }
#endif
            // Overflow retains the original teardown behavior.
            Destroy(gameObject);
        }

        private bool HasBlastLineOfSight(Vector3 origin, Vector3 destination, Transform target) =>
            IsBlastExposed(origin, destination, target, transform, blastCover, ref rays);

        // Shared by projectile and vehicle explosions: streamed-out solid
        // cover has exactly the same authority as active PhysX geometry.
        internal static bool IsBlastExposed(Vector3 origin, Vector3 destination, Transform target,
            Transform sourceRoot, AarisNearbyColliders blastCover, ref RaycastHit[] rays)
        {
            Vector3 delta = destination - origin;
            if (delta.sqrMagnitude < 0.0001f) return true;
            float length = delta.magnitude;
            // Damage candidates may be filtered by damageMask, but solid world cover
            // must still occlude the blast even when it is not damageable.
            Ray ray = new Ray(origin, delta / length);
            int hits = Physics.RaycastNonAlloc(ray, rays, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float blockingDistance = length - 0.02f;
            RaycastHit[] candidates = rays;
            if (hits >= rays.Length)
            {
                // A few hits can prove cover without an exhaustive cast.
                // Bound the repeated filtering when most shapes are ignored.
                if (HasBlockingBlastHit(rays, Mathf.Min(hits, 8), blockingDistance, target, sourceRoot)) return false;
                if (rays.Length < 128)
                {
                    // Keep the larger array for later victims and explosions.
                    candidates = rays = new RaycastHit[128];
                    hits = Physics.RaycastNonAlloc(ray, rays, length,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                }
                if (hits >= rays.Length)
                {
                    candidates = Physics.RaycastAll(ray, length,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                    hits = candidates.Length;
                }
            }
            if (HasBlockingBlastHit(candidates, hits, blockingDistance, target, sourceRoot)) return false;
            // Physics residency is a performance detail, not permission to
            // damage through a wall. Also check pending nearby activation:
            // a grenade can explode during the collider streamer's handoff.
            if (blastCover != null && blastCover.TryGetInactiveCoverHit(
                ray, blockingDistance, checkPendingActivation: true, out _))
                return false;
            return true;
        }

        private static bool HasBlockingBlastHit(RaycastHit[] candidates, int count, float blockingDistance,
            Transform target, Transform sourceRoot)
        {
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = candidates[i];
                if (!(hit.distance < blockingDistance)) continue;
                Collider collider = hit.collider;
                if (collider == null) continue;
                Transform obstacle = collider.transform;
                if ((sourceRoot != null && obstacle.IsChildOf(sourceRoot)) ||
                    obstacle.IsChildOf(target) || target.IsChildOf(obstacle)) continue;
                return true;
            }
            return false;
        }

        private IAarisDamageable FindDamageable(Collider collider)
        {
            for (Transform t = collider.transform; t != null; t = t.parent)
            {
                // Detonation can inspect dozens of overlapping colliders. Reuse
                // one list instead of allocating a MonoBehaviour[] per hierarchy
                // level, keeping the rare explosion path GC-stable on mobile.
                damageableScratch.Clear();
                t.GetComponents(damageableScratch);
                for (int i = 0; i < damageableScratch.Count; i++)
                    if (damageableScratch[i] is IAarisDamageable damageable)
                        return damageable;
            }
            return null;
        }
    }
}
