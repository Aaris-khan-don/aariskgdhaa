using System;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Short, authored doorway and stair polylines on the persistent house
    /// collider. Points are foot positions in collider-local space. This is
    /// bounded local navigation, not a whole-map pathfinder or a NavMesh bake.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisArchitecturalTraversal : MonoBehaviour
    {
        // V5's authored domestic escape windows have a .70 m sill. This is
        // metadata admission only: the unchanged full-height capsule arc,
        // swept collision, support, and landing occupancy checks remain required.
        public const float MaximumAuthoredWindowSill = .70f;
        [Serializable]
        public struct Route
        {
            public string kind;
            public Vector3[] points;
            public float clearWidth;
        }

        [Serializable]
        public struct VaultLink
        {
            // Foot endpoints include the same .08m support offset as virtual walking.
            public Vector3 insideFeet, outsideFeet, openingCenter, openingSize;
            public Quaternion openingRotation;
        }

        public struct VaultArc
        {
            public Vector3 origin, horizontalVelocity, destination;
            public float initialUpSpeed, gravity, duration, elapsed;
            public Vector3 FeetAt(float seconds)
            {
                float t = Mathf.Clamp(seconds, 0f, duration);
                return origin + horizontalVelocity * t + Vector3.up * (initialUpSpeed * t - .5f * gravity * t * t);
            }
            public float UpSpeedAt(float seconds) => initialUpSpeed - gravity * Mathf.Clamp(seconds, 0f, duration);
        }

        private struct PreparedVault
        {
            internal Vector3 inside, outside, centre, normal;
            internal float width, top;
        }

        [SerializeField] private Route[] routes = Array.Empty<Route>();
        [SerializeField] private VaultLink[] vaultLinks = Array.Empty<VaultLink>();
        private Vector3[][] worldPoints;
        private bool[] stairs;
        private PreparedVault[] preparedVaults;
        private int[] vaultOwners;
        private float[] vaultReservedUntil;
        public int RouteCount => routes != null ? routes.Length : 0;
        public int VaultLinkCount => vaultLinks != null ? vaultLinks.Length : 0;
        internal bool IsPrepared => worldPoints != null;

        // Read only the existing ground doorway route. This does not prepare,
        // reserve or change any navigation/interaction route. The caller still
        // resolves actual nearby floor, ceiling and clearance before spawning loot.
        public bool TryGetGroundEntryLootPoints(out Vector3 primary, out Vector3 ammo,
            out Vector3 medical)
        {
            primary = ammo = medical = default;
            if (routes == null || routes.Length > 12) return false;
            for (int i = 0; i < routes.Length; i++)
            {
                Route route = routes[i];
                if (route.kind != "front_entry" || !ValidRoute(route) ||
                    route.points.Length < 3 || route.clearWidth < .8f) continue;
                int last = route.points.Length - 1;
                Vector3 inside = transform.TransformPoint(route.points[last]);
                Vector3 previous = transform.TransformPoint(route.points[last - 1]);
                Vector3 inward = inside - previous;
                if (!Finite(inside) || !Finite(inward) || Mathf.Abs(inward.y) > .12f) continue;
                inward.y = 0f;
                if (inward.sqrMagnitude < .04f) continue;
                inward.Normalize();
                Vector3 side = Vector3.Cross(Vector3.up, inward);
                Vector3 spareAmmo = inside + side * .82f + inward * .25f;
                Vector3 medkit = inside - side * .82f + inward * .55f;
                if (!Finite(spareAmmo) || !Finite(medkit)) continue;
                primary = inside; ammo = spareAmmo; medical = medkit;
                return true;
            }
            return false;
        }

        internal float UpperRoomRise(out bool insideStairs)
        {
            insideStairs = false;
            if (!TryGetGroundEntryLootPoints(out Vector3 entry, out _, out _)) return 0f;
            for (int i = 0; i < routes.Length; i++)
            {
                Route route = routes[i];
                bool interior = route.kind == "interior_L_stairs" || route.kind == "interior_U_stairs";
                if ((!interior && route.kind != "exterior_stairs") || !ValidRoute(route)) continue;
                Vector3 first = transform.TransformPoint(route.points[0]);
                Vector3 last = transform.TransformPoint(route.points[route.points.Length - 1]);
                if (!Finite(first) || !Finite(last)) continue;
                float rise = Mathf.Max(first.y, last.y) - entry.y;
                if (!Finite(rise) || rise < 2.5f || rise > 4f) continue;
                insideStairs = interior;
                return rise;
            }
            return 0f;
        }

        // Only an authored roof stair is proof of access. A ceiling hit
        // alone can also be a sloping cabin roof or a sealed attic.
        internal bool TryRoofLanding(out Vector3 landing)
        {
            landing = default;
            if (routes == null) return false;
            for (int i = 0; i < routes.Length; i++)
            {
                var route = routes[i];
                if (route.kind != "roof_stairs" || route.clearWidth < .8f || !ValidRoute(route)) continue;
                // Loot planning can run before the navigation index. Read
                // just the three endpoints without waking the entire house.
                int end = route.points.Length - 1;
                if (end < 2) continue;
                Vector3 top = Point(end);
                Vector3 start = Point(0), approach = Point(end - 1);
                if (!Finite(top) || !Finite(start) || !Finite(approach) ||
                    top.y - start.y < 1.8f || Mathf.Abs(top.y - approach.y) > .15f) continue;
                landing = top;
                Vector3 Point(int j) => worldPoints != null ? worldPoints[i][j] :
                    transform.TransformPoint(route.points[j]);
                return true;
            }
            return false;
        }

        public void SetRoutes(Route[] authored)
        {
            if (authored == null || authored.Length == 0 || authored.Length > 12)
                throw new ArgumentException("A house requires 1 to 12 bounded traversal routes.", nameof(authored));
            var copy = new Route[authored.Length];
            for (int i = 0; i < authored.Length; i++)
            {
                Route route = authored[i];
                if (!ValidRoute(route))
                    throw new ArgumentException("Invalid architectural traversal route.", nameof(authored));
                copy[i] = new Route { kind = route.kind ?? string.Empty,
                    points = (Vector3[])route.points.Clone(), clearWidth = route.clearWidth };
            }
            routes = copy;
            worldPoints = null;
            stairs = null;
            preparedVaults = null; vaultOwners = null; vaultReservedUntil = null;
        }

        public VaultLink GetAuthoredVaultLink(int index) => vaultLinks[index];

        public void SetVaultLinks(VaultLink[] authored)
        {
            if (authored == null || authored.Length > 2)
                throw new ArgumentException("A house accepts zero to two ground-window vault links.", nameof(authored));
            for (int i = 0; i < authored.Length; i++)
                if (!ValidVault(authored[i])) throw new ArgumentException("Invalid ground-window vault link.", nameof(authored));
            vaultLinks = (VaultLink[])authored.Clone();
            preparedVaults = null; vaultOwners = null; vaultReservedUntil = null;
        }

        /// <summary>Shared native/virtual trajectory. A vault never exceeds the player's .90m jump.</summary>
        public static bool TryCreateVaultArc(Vector3 from, Vector3 to, float openingTop, out VaultArc arc)
        {
            arc = default;
            if (!Finite(from) || !Finite(to) || !Finite(openingTop)) return false;
            Vector3 horizontal = to - from; float riseToLanding = horizontal.y; horizontal.y = 0;
            float distance = horizontal.magnitude;
            // The extra .15m height tolerance accommodates a real controller's skin contact,
            // not an upper-floor drop: authored support endpoints are limited separately to .25m.
            if (distance < 1.7f || distance > 2.65f || Mathf.Abs(riseToLanding) > .40f) return false;
            const float gravity = 21.5f;
            float jumpHeight = Mathf.Min(.90f, openingTop - 1.80f - .10f - from.y);
            if (jumpHeight < .40f) return false;
            float up = Mathf.Sqrt(2f * gravity * jumpHeight);
            float discriminant = up * up - 2f * gravity * riseToLanding;
            if (discriminant <= 0f) return false;
            float duration = (up + Mathf.Sqrt(discriminant)) / gravity;
            if (!Finite(duration) || duration < .32f || duration > .75f || distance / duration > 5.2f) return false;
            arc = new VaultArc { origin = from, destination = to, horizontalVelocity = horizontal / duration,
                initialUpSpeed = up, gravity = gravity, duration = duration, elapsed = 0f };
            return true;
        }

        private void OnValidate()
        { worldPoints = null; stairs = null; preparedVaults = null; vaultOwners = null; vaultReservedUntil = null; }

        private void Start()
        {
            // Expansion prefabs finish placement/scale before Start. Their
            // native collider stays active until the existing grid adopts it.
            if (Application.isPlaying)
                AarisNearbyColliders.RegisterSpawnedArchitecture(GetComponent<MeshCollider>());
        }

        internal bool PrepareCachedGeometry(Matrix4x4 localToWorld)
        {
            worldPoints = null;
            stairs = null;
            preparedVaults = null; vaultOwners = null; vaultReservedUntil = null;
            if (routes == null || routes.Length == 0 || routes.Length > 12) return false;
            var points = new Vector3[routes.Length][];
            var stairFlags = new bool[routes.Length];
            float widthScale = localToWorld.MultiplyVector(Vector3.right).magnitude;
            for (int i = 0; i < routes.Length; i++)
            {
                if (!ValidRoute(routes[i]) || routes[i].clearWidth * widthScale < .8f) return false;
                Vector3[] local = routes[i].points;
                points[i] = new Vector3[local.Length];
                float min = float.PositiveInfinity, max = float.NegativeInfinity;
                for (int p = 0; p < local.Length; p++)
                {
                    Vector3 point = localToWorld.MultiplyPoint3x4(local[p]);
                    if (!Finite(point)) return false;
                    points[i][p] = point;
                    min = Mathf.Min(min, point.y); max = Mathf.Max(max, point.y);
                }
                stairFlags[i] = max - min > .9f;
            }
            worldPoints = points;
            stairs = stairFlags;
            PrepareVaults(localToWorld);
            return true;
        }

        private void PrepareVaults(Matrix4x4 matrix)
        {
            preparedVaults = null; vaultOwners = null; vaultReservedUntil = null;
            if (vaultLinks == null || vaultLinks.Length == 0 || vaultLinks.Length > 2) return;
            Vector3 up = matrix.MultiplyVector(Vector3.up);
            float scale = up.magnitude;
            if (!Finite(scale) || scale <= .0001f || Vector3.Dot(up / scale, Vector3.up) < .9999f ||
                Mathf.Abs(matrix.MultiplyVector(Vector3.right).magnitude - scale) > scale * .001f ||
                Mathf.Abs(matrix.MultiplyVector(Vector3.forward).magnitude - scale) > scale * .001f) return;
            var cache = new PreparedVault[vaultLinks.Length];
            for (int i = 0; i < vaultLinks.Length; i++)
            {
                VaultLink link = vaultLinks[i]; if (!ValidVault(link)) return;
                Vector3 inside = matrix.MultiplyPoint3x4(link.insideFeet), outside = matrix.MultiplyPoint3x4(link.outsideFeet);
                Vector3 centre = matrix.MultiplyPoint3x4(link.openingCenter);
                Vector3 normal = matrix.MultiplyVector(link.openingRotation.normalized * Vector3.forward).normalized;
                float width = link.openingSize.x * scale, height = link.openingSize.y * scale;
                Vector3 difference = inside - outside; difference.y = 0;
                float sill = centre.y - height * .5f - (inside.y - .08f);
                if (!Finite(inside) || !Finite(outside) || !Finite(centre) || !Finite(normal) ||
                    normal.sqrMagnitude < .99f || !Finite(width) || Mathf.Abs(normal.y) > .001f ||
                    width < 1.2f || height < 2f || height > 3f || Mathf.Abs(inside.y - outside.y) > .251f ||
                    difference.sqrMagnitude < 1.9f * 1.9f || difference.sqrMagnitude > 2.5f * 2.5f ||
                    sill < .25f || sill > MaximumAuthoredWindowSill + .015f) return;
                cache[i] = new PreparedVault { inside = inside, outside = outside, centre = centre,
                    normal = normal, width = width, top = centre.y + height * .5f };
            }
            preparedVaults = cache;
            vaultOwners = new int[cache.Length]; vaultReservedUntil = new float[cache.Length];
            for (int i = 0; i < vaultOwners.Length; i++) vaultOwners[i] = -1;
        }

        public bool TryGetPreparedVault(int link, bool fromInside, out Vector3 from, out Vector3 to, out float openingTop)
        {
            from = to = default; openingTop = 0;
            if (preparedVaults == null || link < 0 || link >= preparedVaults.Length) return false;
            PreparedVault item = preparedVaults[link];
            from = fromInside ? item.inside : item.outside; to = fromInside ? item.outside : item.inside;
            openingTop = item.top; return true;
        }

        internal bool FindVaultEndpoint(Vector3 feet, Vector3 heading, int owner, float now,
            ref float best, out int link, out bool fromInside, int excludedLink = -1, bool excludedInside = false)
        {
            link = -1; fromInside = false;
            if (preparedVaults == null || !isActiveAndEnabled || !Finite(feet) || !Finite(heading) ||
                !Finite(now) || now < 0f || float.IsNaN(best)) return false;
            heading.y = 0f;
            for (int i = 0; i < preparedVaults.Length; i++)
            {
                if (vaultReservedUntil[i] > now && vaultOwners[i] != owner) continue;
                for (int end = 0; end < 2; end++)
                {
                    bool inside = end == 0;
                    if (i == excludedLink && inside == excludedInside) continue;
                    Vector3 start = inside ? preparedVaults[i].inside : preparedVaults[i].outside;
                    Vector3 finish = inside ? preparedVaults[i].outside : preparedVaults[i].inside;
                    Vector3 approach = start - feet;
                    if (Mathf.Abs(approach.y) > .18f) continue;
                    approach.y = 0f; float score = approach.sqrMagnitude;
                    if (score > 3.5f * 3.5f) continue;
                    Vector3 through = finish - start; through.y = 0;
                    if (heading.sqrMagnitude > .01f && Vector3.Dot(heading.normalized, through.normalized) < -.15f) continue;
                    if (score >= best) continue;
                    best = score; link = i; fromInside = inside;
                }
            }
            return link >= 0;
        }

        internal bool TryReserveVault(int link, int owner, float now, float seconds)
        {
            if (preparedVaults == null || link < 0 || link >= preparedVaults.Length || owner < 0 || owner >= 100 ||
                !Finite(now) || now < 0f || !Finite(seconds) || seconds <= 0 || seconds > 1.5f ||
                now + seconds <= now) return false;
            if (vaultReservedUntil[link] > now && vaultOwners[link] != owner) return false;
            vaultOwners[link] = owner; vaultReservedUntil[link] = now + seconds; return true;
        }

        internal void ReleaseVault(int link, int owner)
        {
            if (vaultOwners == null || link < 0 || link >= vaultOwners.Length || vaultOwners[link] != owner) return;
            vaultOwners[link] = -1; vaultReservedUntil[link] = 0;
        }

        internal bool VaultStartAligned(int link, bool fromInside, Vector3 feet)
        {
            if (!Finite(feet) ||
                !TryGetPreparedVault(link, fromInside, out Vector3 start, out Vector3 finish, out _)) return false;
            Vector3 difference = feet - start;
            if (Mathf.Abs(difference.y) > .14f) return false;
            difference.y = 0;
            // Reject an offset that would spend a limited admission slot
            // before inevitably failing the arc distance check.
            Vector3 travel = finish - feet;
            travel.y = 0f;
            return difference.sqrMagnitude <= .16f * .16f && travel.sqrMagnitude <= 2.65f * 2.65f;
        }

        internal int PointCount(int route) => IsPrepared && route >= 0 && route < worldPoints.Length
            ? worldPoints[route].Length : 0;

        internal Vector3 Point(int route, int point) => worldPoints[route][point];

        internal bool IsStair(int route) => IsPrepared && stairs[route];

        // Public supply drops land on open ground. Preserve the authored way
        // out of a house while suppressing optional visits on the way there.
        // Door routes are baked outside-to-inside; stairs exit at their lower
        // endpoint. This selects intent only, never movement clearance.
        internal int GroundExitDirection(int route)
        {
            if (!IsPrepared || route < 0 || route >= worldPoints.Length) return 0;
            if (stairs[route])
            {
                Vector3[] points = worldPoints[route];
                float rise = points[points.Length - 1].y - points[0].y;
                return rise > .9f ? -1 : rise < -.9f ? 1 : 0;
            }
            return routes[route].kind == "front_entry" || routes[route].kind == "back_entry" ? -1 : 0;
        }

        // Search only endpoints. Picking a geometrically close middle point
        // would route a ground-floor bot directly through an upper slab.
        internal bool FindEndpoint(Vector3 feet, bool preferUpperFloor, ref float bestScore,
            out int route, out int firstPoint, out int direction,
            int excludedRoute = -1, int excludedPoint = -1)
        {
            route = firstPoint = -1;
            direction = 0;
            if (!IsPrepared || !isActiveAndEnabled || !Finite(feet) || float.IsNaN(bestScore)) return false;
            for (int r = 0; r < worldPoints.Length; r++)
            {
                Vector3[] points = worldPoints[r];
                for (int end = 0; end < 2; end++)
                {
                    int p = end == 0 ? 0 : points.Length - 1;
                    if (r == excludedRoute && p == excludedPoint) continue;
                    Vector3 delta = points[p] - feet;
                    if (Mathf.Abs(delta.y) > .55f) continue;
                    delta.y = 0f;
                    float distanceSquared = delta.sqrMagnitude;
                    // Stairs are local decisions after entry. Do not attract
                    // outdoor rivals through a wall to a distant stair foot.
                    float range = stairs[r] ? 3.5f : 6f;
                    if (distanceSquared > range * range) continue;
                    if (stairs[r] && !preferUpperFloor &&
                        end == (points[0].y <= points[points.Length - 1].y ? 0 : 1)) continue;
                    float score = distanceSquared;
                    if (stairs[r] && preferUpperFloor) score *= .18f;
                    if (score >= bestScore) continue;
                    bestScore = score;
                    route = r; firstPoint = p; direction = end == 0 ? 1 : -1;
                }
            }
            return route >= 0;
        }

        private static bool ValidRoute(Route value)
        {
            if (value.points == null || value.points.Length < 2 || value.points.Length > 24 ||
                !Finite(value.clearWidth) || value.clearWidth <= 0f) return false;
            for (int i = 0; i < value.points.Length; i++)
                if (!Finite(value.points[i])) return false;
            return true;
        }

        private static bool ValidVault(VaultLink value)
        {
            Quaternion q = value.openingRotation;
            float norm = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            return Finite(value.insideFeet) && Finite(value.outsideFeet) && Finite(value.openingCenter) && Finite(value.openingSize) &&
                value.openingSize.x > 0 && value.openingSize.y > 0 && value.openingSize.z > 0 &&
                Finite(norm) && norm > .00001f;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }

    // A real capsule contact from the latest Move. Low risers remain under
    // CharacterController.stepOffset; only walls project horizontal travel.
    internal struct AarisWallContact
    {
        private Vector3 normal;
        private float mostOpposed;
        private int frame;

        internal void Record(ControllerColliderHit hit, CharacterController capsule, float step)
        {
            if (capsule == null || Mathf.Abs(hit.normal.y) > .2f) return;
            if (hit.point.y <= capsule.bounds.min.y + step + capsule.skinWidth + .02f) return;
            Vector3 flat = hit.normal;
            flat.y = 0f;
            float opposing = -Vector3.Dot(flat, hit.moveDirection);
            int currentFrame = Time.frameCount;
            if (opposing <= .001f || (frame == currentFrame && opposing <= mostOpposed)) return;
            frame = currentFrame;
            mostOpposed = opposing;
            normal = flat.normalized;
        }

        internal bool TryNormal(Vector3 movement, out Vector3 wall)
        {
            wall = normal;
            return Time.frameCount - frame <= 1 && Vector3.Dot(movement, wall) < -.001f;
        }
    }
}
