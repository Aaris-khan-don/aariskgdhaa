using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Offline door/glass damageable for houses with genuine wall openings.
    /// Uses the existing gun/grenade IAarisDamageable path, not network messages.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisBreakablePanel : MonoBehaviour, IAarisDamageableWithHealth
    {
        private const float NearRadius = 3.2f;
        private const float NearFloorTolerance = 1.8f;
        private const float OpenAngle = 95f;
        private const float OpenSpeed = 230f;
        private Transform leaf, player, house;
        private Collider solid;
        private Vector3 doorwayCenter, worldDoorwayCenter;
        private float nextFarCheck, nextBlockedDoorCheck;
        private float health, lastNear = -999f, currentAngle, openDirection = 1f;
        private bool isDoor, destroyed;
        private int lastSwingDirection;
        private Collider[] blockers;
        private Collider[] crowdedBlockers;

        public bool IsBroken => destroyed;
        public float CurrentHealth => Mathf.Max(0f, health);
        public bool IsOpen => isDoor && (destroyed || Mathf.Abs(currentAngle) > 80f);

        public void Configure(Transform panel, Collider panelCollider,
            Transform nearbyPlayer, bool door, float hitPoints, Transform houseRoot)
        {
            leaf = panel;
            solid = panelCollider;
            player = nearbyPlayer;
            isDoor = door;
            house = houseRoot;
            if (isDoor)
            {
                // Cache the real CLOSED door-leaf center, not the hinge pivot
                // or the house origin. Offset/rotated houses then activate at
                // their visible doorway rather than several metres away.
                // This work happens once at construction, never per frame.
                Vector3 closedLeafCenter = leaf != null
                    ? leaf.position : transform.position;
                worldDoorwayCenter = closedLeafCenter;
                doorwayCenter = house != null
                    ? house.InverseTransformPoint(closedLeafCenter) : closedLeafCenter;
            }
            health = Mathf.Max(1f, hitPoints);
            enabled = door; // windows do no per-frame polling
        }

        private void Update()
        {
            if (destroyed || leaf == null || !isDoor) return;
            bool near = false;
            if (player != null && house != null)
            {
                Vector3 approach = player.position - worldDoorwayCenter;
                // Closed doors far from the player need only a 4 Hz check.
                // Once approached/opened they continue animating at full
                // frame rate so closing safety and swing are unchanged.
                if (approach.sqrMagnitude > 16f * 16f &&
                    Mathf.Abs(currentAngle) < 0.01f &&
                    Time.time - lastNear > 1.5f)
                {
                    if (Time.time < nextFarCheck) return;
                    nextFarCheck = Time.time + 0.25f;
                }
                near = Mathf.Abs(approach.y) <= NearFloorTolerance &&
                    approach.x * approach.x + approach.z * approach.z <= NearRadius * NearRadius;
            }
            if (near)
            {
                lastNear = Time.time;
                // Decide the swing only while the panel is essentially closed.
                // A player approaching from the exterior (negative local Z)
                // gets an inward-opening door, not a solid door leaf pushed
                // into their CharacterController. The hinge side stays unchanged.
                if (Mathf.Abs(currentAngle) < 1f)
                    openDirection = house.InverseTransformPoint(player.position).z <
                        doorwayCenter.z ? -1f : 1f;
            }
            bool shouldOpen = near || Time.time - lastNear < 1.5f;
            // Never shut a moving solid door across a player, car or other
            // interactive collider. Saturated queries also fail open.
            if (!shouldOpen && Mathf.Abs(currentAngle) > .01f)
            {
                float now = Time.time;
                if (now < nextBlockedDoorCheck) shouldOpen = true;
                else if (ClosingBlocked())
                {
                    // Recheck a known blocker at 8 Hz while holding the door
                    // open. Continue checking every frame once it can close.
                    nextBlockedDoorCheck = now + 0.125f;
                    shouldOpen = true;
                }
            }
            float targetAngle = shouldOpen ? OpenAngle * openDirection : 0f;
            float next = Mathf.MoveTowards(currentAngle, targetAngle,
                OpenSpeed * Time.deltaTime);
            if (Mathf.Abs(next - currentAngle) > .001f)
            {
                // Emit one cue when a genuinely moving leaf starts opening or
                // closing. Never allocate per frame or play sounds on idle doors.
                int swing = Mathf.Abs(next) > Mathf.Abs(currentAngle) ? 1 : -1;
                if (swing != lastSwingDirection)
                {
                    lastSwingDirection = swing;
                    AarisAudioDirector.DoorSwing(worldDoorwayCenter, swing < 0);
                }
                currentAngle = next;
                transform.localRotation = Quaternion.Euler(0f, currentAngle, 0f);
            }
        }

        private bool ClosingBlocked()
        {
            if (leaf == null) return false;
            // Doorframe safety volume, regardless of current swing angle.
            // Check the exact doorway that triggered the swing. The panel
            // collider still rotates with its hinge and is never disabled.
            Vector3 middle = worldDoorwayCenter;
            Vector3 halfExtents = new Vector3(.9f, 1.20f, .95f);
            // Windows never close. Allocate door scratch only when a closing query needs it.
            if (blockers == null) blockers = new Collider[16];
            int hits = Physics.OverlapBoxNonAlloc(middle, halfExtents,
                blockers, house.rotation, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            Collider[] candidates = blockers;
            if (hits >= blockers.Length)
            {
                // A full NonAlloc buffer is unordered and incomplete. Dense
                // foliage/house colliders must not keep a clear door open forever
                // merely because harmless terrain/self contacts filled 16 slots.
                if (crowdedBlockers == null) crowdedBlockers = new Collider[64];
                candidates = crowdedBlockers;
                hits = Physics.OverlapBoxNonAlloc(middle, halfExtents,
                    crowdedBlockers, house.rotation, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                if (hits >= crowdedBlockers.Length)
                {
                    // Closing safety is an infrequent 8 Hz query. On extreme
                    // saturation, inspect the complete set before deciding.
                    candidates = Physics.OverlapBox(middle, halfExtents,
                        house.rotation, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore);
                    hits = candidates.Length;
                }
            }
            for (int i = 0; i < hits; i++)
            {
                var hit = candidates[i];
                if (hit == null || hit is TerrainCollider || hit.transform.IsChildOf(house))
                    continue;
                return true;
            }
            return false;
        }

        public void ApplyDamage(float amount, GameObject attacker)
        {
            if (destroyed || health <= 0f || float.IsNaN(amount) ||
                float.IsInfinity(amount) || amount <= 0f)
                return;
            health -= amount;
            if (health > 0f) return;
            destroyed = true;
            if (solid != null) solid.enabled = false;
            if (leaf != null)
            {
                // Four bounded decorative fragments; no projectiles, persistent
                // Rigidbody piles, debris collisions or per-instance textures.
                var renderer = leaf.GetComponent<Renderer>();
                var surface = renderer != null ? renderer.sharedMaterial : null;
                if (surface != null) SpawnFragments(surface);
                leaf.gameObject.SetActive(false);
            }
            enabled = false;
        }

        private void SpawnFragments(Material surface)
        {
            int count = isDoor ? 3 : 4;
            for (int i = 0; i < count; i++)
            {
                var shard = GameObject.CreatePrimitive(PrimitiveType.Cube);
                shard.name = isDoor ? "ShortLivedWoodFragment" : "ShortLivedGlassFragment";
                shard.transform.position = leaf.TransformPoint(
                    new Vector3(((i & 1) * 2 - 1) * .22f,
                        .25f + .3f * (i / 2), 0f));
                shard.transform.localScale = isDoor
                    ? new Vector3(.13f, .28f, .05f)
                    : new Vector3(.14f, .11f, .025f);
                shard.GetComponent<Renderer>().sharedMaterial = surface;
                shard.GetComponent<Collider>().enabled = false;
                var body = shard.AddComponent<Rigidbody>();
                body.mass = .09f;
                body.AddForce(new Vector3((i & 1) == 0 ? -1f : 1f, 1.6f,
                    (i & 2) == 0 ? -1f : 1f), ForceMode.Impulse);
                Object.Destroy(shard, 1.1f);
            }
        }
    }
}
