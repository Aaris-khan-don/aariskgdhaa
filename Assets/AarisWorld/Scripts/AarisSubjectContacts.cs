using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    // A single shared visual-only contact batch. The original gameplay
    // colliders, grounding and shadows remain authoritative.
    [DefaultExecutionOrder(360)]
    internal sealed class AarisSubjectContacts : MonoBehaviour
    {
        private struct Entry
        {
            internal Transform root, visual, leftFoot, rightFoot;
            internal CharacterController capsule;
            internal AarisVehicleMotor vehicle;
            internal Vector2 size;
            internal float range, clearance, anchorOffset, nextProbe, bikeAxleHalfSpan;
            internal Vector3 sample, normal, frameAnchor;
            internal bool valid, wheelPlane;
        }
        private const int Capacity=96;
        private static AarisSubjectContacts instance;
        private readonly Entry[] entries=new Entry[Capacity];
        // Body plus four tyres is the largest stamp group. 480 matrices
        // fit Unity's 511-instance limit with both transform matrices.
        private readonly Matrix4x4[] matrices = new Matrix4x4[Capacity * 5];
        private readonly int[] candidates = new int[Capacity];
        private readonly RaycastHit[] hits=new RaycastHit[16];
        private readonly Plane[] frustum=new Plane[6];
        private Camera cameraCache;
        private Material paint;
        private Mesh quad;
        private float cameraRetry;
        internal int LastProbeCount { get; private set; }
        internal int LastDrawCount { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { instance=null; }

        // Prepare the shared material and mesh while the first crate is
        // warming. Empty pool entries do not own a draw or a probe slot.
        internal static void Prepare()
        {
            if (instance != null || !Application.isPlaying || !SystemInfo.supportsInstancing) return;
            var host = new GameObject("Aaris shared subject contacts");
            instance = host.AddComponent<AarisSubjectContacts>();
        }

        internal static void Unregister(Transform root)
        {
            if (instance == null || ReferenceEquals(root, null)) return;
            var slots = instance.entries;
            for (int i = 0; i < slots.Length; i++)
            {
                if (!ReferenceEquals(slots[i].root, root)) continue;
                slots[i] = default;
                return;
            }
        }

        internal static void Register(Transform root, Vector2 size, float clearance,
            float range, CharacterController capsule = null, Transform visual = null,
            float anchorOffset = 0f, Transform leftFoot = null, Transform rightFoot = null,
            AarisVehicleMotor vehicle = null, float bikeAxleHalfSpan = 0f)
        {
            if (root == null) return;
            Prepare();
            if (instance == null || instance.paint == null) return;
            int free = -1;
            for (int i = 0; i < Capacity; i++)
            {
                Transform owner = instance.entries[i].root;
                if (ReferenceEquals(owner, root)) { free = i; break; }
                if (free < 0 && (ReferenceEquals(owner, null) || owner == null)) free = i;
            }
            if (free<0) return;
            instance.entries[free]=new Entry {
                root = root, visual = visual, capsule = capsule, size = size,
                range = range, clearance = clearance, anchorOffset = anchorOffset,
                leftFoot = leftFoot, rightFoot = rightFoot, vehicle = vehicle, bikeAxleHalfSpan = bikeAxleHalfSpan
            };
        }

        private void Awake()
        {
            Material template=Resources.Load<Material>("AarisRivalContactMaterial");
            if (template==null || template.shader==null || !template.shader.isSupported) return;
            paint=new Material(template) { name="Aaris shared subject contact",enableInstancing=true,
                hideFlags=HideFlags.HideAndDontSave };
            paint.SetFloat("_Opacity",.28f);
            // Road meshes sit up to 0.12 m above the TerrainCollider.
            paint.SetFloat("_ReceiverDepthBias", .13f);
            quad = CreateContactMesh();
        }

        internal static Mesh CreateContactMesh()
        {
            // The contact shader is neutral outside the inscribed circle.
            // Clip only its empty corners (slightly outside the tangent to allow for half precision).
            const float side = .208f;
            var points = new[] {
                new Vector3(-.5f, 0f, -side), new Vector3(-.5f, 0f, side),
                new Vector3(-side, 0f, .5f), new Vector3(side, 0f, .5f),
                new Vector3(.5f, 0f, side), new Vector3(.5f, 0f, -side),
                new Vector3(side, 0f, -.5f), new Vector3(-side, 0f, -.5f)
            };
            var uv = new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++)
                uv[i] = new Vector2(points[i].x + .5f, points[i].z + .5f);
            var mesh = new Mesh { name = "Aaris soft ground contact", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = points;
            mesh.uv = uv;
            mesh.triangles = new[] { 0,1,2, 0,2,3, 0,3,4, 0,4,5, 0,5,6, 0,6,7 };
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }

        private static Vector3 Anchor(ref Entry e)
        {
            Vector3 p=e.root.position;
            if (e.capsule!=null) p.y=e.capsule.bounds.min.y;
            else p.y += e.anchorOffset;
            return p;
        }

        private void Probe(ref Entry e)
        {
            e.valid=false;
            Vector3 p = e.frameAnchor;
            int count=Physics.RaycastNonAlloc(p+Vector3.up*.45f,Vector3.down,
                hits,.45f+e.clearance,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore);
            if (count>=hits.Length) return;
            float nearest=float.PositiveInfinity;
            for (int i=0;i<count;i++)
            {
                var h=hits[i];
                // Unordered hits can include lower floors. Only an eligible
                // receiver may tighten the distance for subsequent hits.
                if (h.normal.y < .72f || h.distance >= nearest ||
                    Mathf.Abs(p.y - h.point.y) > e.clearance) continue;
                Collider surface = h.collider;
                if (surface == null || surface is CharacterController ||
                    surface.attachedRigidbody != null || surface.transform.IsChildOf(e.root)) continue;
                nearest=h.distance;e.sample=h.point;e.normal=h.normal;e.valid=true;
            }
        }

        private void LateUpdate()
        {
            LastProbeCount=LastDrawCount=0;
            if (paint==null || quad==null) return;
            float now=Time.unscaledTime;
            if (cameraCache==null || !cameraCache.isActiveAndEnabled)
            {
                if (now<cameraRetry) return;
                cameraRetry=now+.45f;
                cameraCache=Camera.main;
            }
            if (cameraCache==null || !cameraCache.isActiveAndEnabled) return;
            DrawContacts(cameraCache);
        }

        private void DrawContacts(Camera camera)
        {
            LastProbeCount = LastDrawCount = 0;
            float now = Time.unscaledTime;
            Vector3 eye = camera.transform.position;
            GeometryUtility.CalculateFrustumPlanes(camera, frustum);
            int firstDue = -1, secondDue = -1, candidateCount = 0;
            for (int i=0;i<Capacity;i++)
            {
                ref Entry e=ref entries[i];
                if (ReferenceEquals(e.root, null)) continue;
                if (e.root == null)
                {
                    // Release destroyed Unity wrappers once, including their component references.
                    e = default;
                    continue;
                }
                if (e.capsule != null && (!e.capsule.enabled || !e.capsule.isGrounded))
                { e.valid = false; continue; }
                // Most registered supplies are further away than their contact
                // radius. Reject them before querying the native hierarchy.
                Vector3 p = Anchor(ref e);
                if ((eye - p).sqrMagnitude > e.range * e.range ||
                    !GeometryUtility.TestPlanesAABB(frustum, new Bounds(p,
                        new Vector3(e.size.x, 2f, e.size.y))) ||
                    !e.root.gameObject.activeInHierarchy ||
                    (e.visual != null && !e.visual.gameObject.activeInHierarchy))
                { e.valid = false; continue; }
                candidates[candidateCount++] = i;
                e.frameAnchor = p;
                bool useWheelPlane = e.vehicle != null && e.vehicle.IsOccupied;
                if (useWheelPlane != e.wheelPlane)
                {
                    e.wheelPlane = useWheelPlane;
                    e.valid = false;
                    e.nextProbe = 0f;
                }
                // An occupied car already samples both axles in FixedUpdate.
                // In the air, skip its shadow and leave ray slots for other subjects.
                if (e.wheelPlane)
                    e.valid = e.vehicle.TryGetWheelShadowPlane(out e.sample, out e.normal);
                else if (e.nextProbe <= now)
                {
                    // Strict comparisons retain registration-slot order for equal deadlines.
                    if (firstDue < 0 || e.nextProbe < entries[firstDue].nextProbe)
                    {
                        secondDue = firstDue;
                        firstDue = i;
                    }
                    else if (secondDue < 0 || e.nextProbe < entries[secondDue].nextProbe)
                        secondDue = i;
                }
            }
            ProbeDueContact(firstDue, now);
            ProbeDueContact(secondDue, now);
            for (int i = 0; i < candidateCount; i++)
            {
                ref Entry e = ref entries[candidates[i]];
                if (!e.valid) continue;
                Vector3 p = e.frameAnchor, n = e.normal, s = e.sample;
                float dx = p.x - s.x, dz = p.z - s.z;
                // A wheel plane can be off-centre if one side is unloaded.
                float maxOffset = e.wheelPlane ? 2.5f : .65f;
                if (dx * dx + dz * dz > maxOffset * maxOffset) { e.valid = false; continue; }
                float y = PlaneHeight(s, n, p);
                if (Mathf.Abs(p.y - y) > e.clearance) { e.valid = false; continue; }
                float fade = Mathf.Clamp01((e.range - (eye - p).magnitude) / (e.range * .3f));
                if (fade <= 0f) continue;
                Vector3 forward = Vector3.ProjectOnPlane(e.root.forward, n);
                if (forward.sqrMagnitude < .01f) continue;

                Quaternion rotation = Quaternion.LookRotation(forward, n);
                bool prone = e.capsule != null && e.capsule.height < .85f;
                if (!prone && e.leftFoot != null && e.rightFoot != null)
                {
                    PlaceFootContact(ref e, e.leftFoot.position, rotation, fade);
                    PlaceFootContact(ref e, e.rightFoot.position, rotation, fade);
                }
                else
                {
                    AddContact(new Vector3(p.x, y, p.z), n, rotation,
                        e.size.x * fade, (prone ? 1.5f : e.size.y) * fade);
                    // Reuse this receiver plane and the wheels' existing visual
                    // poses. Far subjects keep the single body contact.
                    if (fade >= .42f)
                        AddTyreContacts(ref e, rotation, fade);
                }
            }
            if (LastDrawCount == 0) return;
            var render = new RenderParams(paint)
            {
                // Layer filtering keeps the batch visible to offscreen game
                // cameras, which can skip a camera-specific instanced draw.
                layer = gameObject.layer,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off
            };
            Graphics.RenderMeshInstanced(render, quad, 0, matrices, LastDrawCount);
        }

        private void ProbeDueContact(int index, float now)
        {
            if (index < 0) return;
            entries[index].nextProbe = now + .25f;
            Probe(ref entries[index]);
            LastProbeCount++;
        }

        private static float PlaneHeight(Vector3 point, Vector3 normal, Vector3 position)
        {
            return point.y - (normal.x * (position.x - point.x) +
                normal.z * (position.z - point.z)) / normal.y;
        }

        private void PlaceFootContact(ref Entry e, Vector3 foot, Quaternion rotation, float fade)
        {
            float floor = PlaneHeight(e.sample, e.normal, foot);
            float height = foot.y - floor;
            if (height < -.10f) return;
            // Ankle height above its shared support plane shrinks the shoe
            // contact during the swing phase without another raycast.
            float scale = fade * Mathf.Clamp01((.31f - height) / .14f);
            if (scale <= .02f) return;
            AddContact(new Vector3(foot.x, floor, foot.z), e.normal, rotation,
                .30f * scale, .43f * scale);
        }

        private void AddTyreContacts(ref Entry e, Quaternion rotation, float fade)
        {
            if (e.vehicle != null)
            {
                for (int i = 0; i < 4; i++)
                    if (e.vehicle.TryGetTyreContactCentre(i, out Vector3 centre, out float radius))
                        AddTyreContact(ref e, centre, rotation, radius, fade);
            }
            else if (e.bikeAxleHalfSpan > 0f && e.visual != null)
            {
                float radius = .332f * Mathf.Abs(e.visual.lossyScale.y);
                Vector3 axle = new Vector3(0f, .332f, e.bikeAxleHalfSpan);
                AddTyreContact(ref e, e.visual.TransformPoint(axle), rotation, radius, fade);
                axle.z = -axle.z;
                AddTyreContact(ref e, e.visual.TransformPoint(axle), rotation, radius, fade);
            }
        }

        private void AddTyreContact(ref Entry e, Vector3 centre, Quaternion rotation,
            float radius, float fade)
        {
            float floor = PlaneHeight(e.sample, e.normal, centre);
            // Avoid grounding a lifted tyre on the shared chassis plane.
            if (Mathf.Abs(centre.y - floor - radius) > .09f) return;
            float width = (e.vehicle == null ? .75f : .95f) * radius * fade;
            AddContact(new Vector3(centre.x, floor, centre.z), e.normal, rotation,
                width, 1.43f * radius * fade);
        }

        private void AddContact(Vector3 position, Vector3 normal, Quaternion rotation,
            float width, float length)
        {
            matrices[LastDrawCount++] = Matrix4x4.TRS(position + normal * .018f,
                rotation, new Vector3(width, 1f, length));
        }

        private void OnDestroy()
        {
            if (instance==this) instance=null;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                if (quad!=null) DestroyImmediate(quad);
                if (paint!=null) DestroyImmediate(paint);
                return;
            }
#endif
            if (quad!=null) Destroy(quad);
            if (paint!=null) Destroy(paint);
        }
    }
}
