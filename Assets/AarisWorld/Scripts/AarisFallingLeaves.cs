using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    // Optional, camera-local cosmetics. The immutable baked anchors and the
    // shared weather clock are authoritative; this never changes game damage.
    [DefaultExecutionOrder(-240)]
    public sealed class AarisFallingLeaves : MonoBehaviour
    {
        private const int Capacity = AarisLeafMotion.Capacity;
        private const int CandidateCapacity = 64;
        private const int HistoryCapacity = 64;
        private const int MaximumPlansPerFrame = 2;
        private const int MaximumQueriesPerFrame = 3;
        private const int PathSteps = 32;
        private const int MaximumPhysicsQueriesPerFrame = 40;
        private const float NaturalRadius = 28f;
        private const float VisibleDistance = 42f;
        private const float ContactClearance = 0.025f;
        private const int WorldMask = Physics.DefaultRaycastLayers & ~(1 << 8);
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");

        private enum State : byte { Free, Reserved, Airborne, Settling, Resting }
        private enum Cause : byte { Wind, Blast, Recoil, Bullet }

        private struct Slot
        {
            internal State state;
            internal Cause cause;
            internal int anchorId, treeId;
            internal uint seed;
            internal double due, releasedAt, blastStartedAt;
            internal Vector3 blast, impulse;
            internal float radius, intensity;
            internal AarisLeafMotion.Flight flight;
            internal Bounds bounds;
        }

        private struct TreeHistory
        {
            internal bool occupied, gustArmed;
            internal int treeId;
            internal uint sampledIn;
            internal float reserve;
            internal double touchedAt, refilledAt, naturalAfter;
        }

        private struct GroundTile
        {
            internal Terrain terrain;
            internal TerrainCollider collider;
            internal TerrainData data;
            internal Vector3 origin, size;
        }

        private readonly Slot[] slots = new Slot[Capacity];
        private readonly TreeHistory[] histories = new TreeHistory[HistoryCapacity];
        private readonly AarisLeafSourceIndex.Source[] candidates =
            new AarisLeafSourceIndex.Source[CandidateCapacity];
        private readonly float[] weights = new float[CandidateCapacity];
        private readonly RaycastHit[] hitBuffer = new RaycastHit[16];
        private readonly GroundTile[] groundTiles = new GroundTile[8];
        private readonly AarisLeafMotion.Buffer gpu = new AarisLeafMotion.Buffer();

        private GameObject owner;
        private AarisLeafSourceIndex sources;
        private Mesh poolMesh;
        private Material material;
        private Shader treeShader;
        private MeshRenderer poolRenderer;
        private Camera view;
        private Coroutine loading;
        private int groundCount, admissionFrame = -1, queryCount, blastCount, physicsQueriesThisFrame;
        private uint sequence = 1, naturalScan;
        private double epoch, cameraSearchAt, naturalCheckAt, calmAt, bulletAfter, rustleAfter;
        private bool ready, unavailable, suspended, boundsDirty, exhaustedPhysicsBudget;

        internal static AarisFallingLeaves Active { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Active = null;

        internal static void Ensure(GameObject owner)
        {
            if (owner == null) return;
            if (Active != null)
            {
                if (Active.owner == owner) Active.enabled = true;
                return;
            }
            var child = new GameObject("Aaris Falling Leaves (32 pooled)");
            child.transform.SetParent(owner.transform, false);
            var effect = child.AddComponent<AarisFallingLeaves>();
            effect.owner = owner;
        }

        internal static void SetOwnerEnabled(GameObject owner, bool value)
        {
            if (Active != null && Active.owner == owner) Active.enabled = value;
        }

        internal static bool TryGetWarmup(out Mesh mesh, out Material material)
        {
            AarisFallingLeaves effect = Active;
            mesh = effect != null && effect.ready ? effect.poolMesh : null;
            material = effect != null && effect.ready ? effect.material : null;
            return mesh != null && material != null;
        }

        private void Awake()
        {
            if (Active != null && Active != this) { enabled = false; return; }
            Active = this;
            epoch = Time.timeAsDouble;
            ScheduleWeather(epoch);
        }

        private void OnEnable()
        {
            if (Active != this) return;
            suspended = false;
            if (!ready && !unavailable && loading == null)
                loading = StartCoroutine(Initialize());
        }

        private IEnumerator Initialize()
        {
            // All allocation and native resource integration belongs to setup,
            // never the gun/grenade callbacks. The shared loading gate can defer
            // this decoration while essential world and player work has priority.
            yield return null;
            ResourceRequest request = null;
            while (isActiveAndEnabled && request == null)
            {
                request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<TextAsset>(
                    "Foliage/leaf_sources");
                if (request == null) yield return null;
            }
            if (!isActiveAndEnabled) yield break;
            yield return request;
            TextAsset indexAsset = request.asset as TextAsset;
            if (indexAsset == null) { MarkUnavailable(); yield break; }
            while (isActiveAndEnabled && !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                yield return null;
            if (!isActiveAndEnabled) yield break;
            sources = AarisLeafSourceIndex.Read(indexAsset);
            if (sources == null) { MarkUnavailable(); yield break; }
            yield return null;

            request = null;
            while (isActiveAndEnabled && request == null)
            {
                request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Texture2D>(
                    "Foliage/leaf_atlas");
                if (request == null) yield return null;
            }
            if (!isActiveAndEnabled) yield break;
            yield return request;
            Texture2D atlas = request.asset as Texture2D;
            if (atlas == null) { MarkUnavailable(); yield break; }
            yield return null;

            request = null;
            while (isActiveAndEnabled && request == null)
            {
                request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Shader>(
                    "Shaders/AarisFallingLeaves");
                if (request == null) yield return null;
            }
            if (!isActiveAndEnabled) yield break;
            yield return request;
            Shader shader = request.asset as Shader;
            if (shader == null || !shader.isSupported) { MarkUnavailable(); yield break; }
            while (isActiveAndEnabled && !AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild())
                yield return null;
            if (!isActiveAndEnabled) yield break;

            CacheGroundTiles();
            if (groundCount == 0) { MarkUnavailable(); yield break; }
            treeShader = Shader.Find("Aaris/Nature/SpeedTree8Mobile");
            BuildPool(shader, atlas);
            epoch = Time.timeAsDouble;
            ScheduleWeather(epoch);
            ready = true;
            loading = null;
        }

        private void MarkUnavailable()
        {
            // A missing/unsupported bake leaves the native forest intact. Never
            // replace it with random points in empty sky or generated textures.
            unavailable = true;
            sources = null;
            loading = null;
        }

        private void CacheGroundTiles()
        {
            Terrain[] terrains = Terrain.activeTerrains; // setup only
            groundCount = 0;
            for (int i = 0; i < terrains.Length && groundCount < groundTiles.Length; i++)
            {
                Terrain terrain = terrains[i];
                if (terrain == null || terrain.terrainData == null) continue;
                TerrainCollider collider = terrain.GetComponent<TerrainCollider>();
                if (collider == null || !collider.enabled) continue;
                Vector3 size = terrain.terrainData.size;
                if (!AarisLeafMotion.Finite(size) || size.x <= 0f || size.z <= 0f) continue;
                groundTiles[groundCount++] = new GroundTile
                {
                    terrain = terrain, collider = collider, data = terrain.terrainData,
                    origin = terrain.GetPosition(), size = size
                };
            }
        }

        private void BuildPool(Shader shader, Texture2D atlas)
        {
            var vertices = new Vector3[Capacity * 4];
            var uv = new Vector2[vertices.Length];
            var ids = new Vector2[vertices.Length];
            var triangles = new int[Capacity * 6];
            for (int i = 0; i < Capacity; i++)
            {
                int v = i * 4, t = i * 6;
                vertices[v] = new Vector3(-0.5f, -0.5f, 0f);
                vertices[v + 1] = new Vector3(-0.5f, 0.5f, 0f);
                vertices[v + 2] = new Vector3(0.5f, 0.5f, 0f);
                vertices[v + 3] = new Vector3(0.5f, -0.5f, 0f);
                uv[v] = Vector2.zero; uv[v + 1] = Vector2.up;
                uv[v + 2] = Vector2.one; uv[v + 3] = Vector2.right;
                for (int j = 0; j < 4; j++) ids[v + j] = new Vector2(i, 0f);
                triangles[t] = v; triangles[t + 1] = v + 1; triangles[t + 2] = v + 2;
                triangles[t + 3] = v; triangles[t + 4] = v + 2; triangles[t + 5] = v + 3;
            }
            poolMesh = new Mesh { name = "Aaris 32 Shared Leaf Cards" };
            poolMesh.vertices = vertices; poolMesh.uv = uv; poolMesh.uv2 = ids;
            poolMesh.triangles = triangles;
            poolMesh.bounds = new Bounds(Vector3.zero, Vector3.one);
            poolMesh.UploadMeshData(true);
            GetOrAdd<MeshFilter>().sharedMesh = poolMesh;
            poolRenderer = GetOrAdd<MeshRenderer>();
            material = new Material(shader) { name = "Aaris Falling Leaves Runtime" };
            material.SetTexture(BaseMapId, atlas);
            poolRenderer.sharedMaterial = material;
            poolRenderer.shadowCastingMode = ShadowCastingMode.Off;
            poolRenderer.receiveShadows = true;
            poolRenderer.lightProbeUsage = LightProbeUsage.Off;
            poolRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            poolRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            poolRenderer.enabled = false;
            gpu.Upload(material); // establish all eight arrays at the final capacity
        }

        private T GetOrAdd<T>() where T : Component
        {
            T component = GetComponent<T>();
            return component != null ? component : gameObject.AddComponent<T>();
        }

        private bool CanAdmit => ready && isActiveAndEnabled && !suspended &&
            sources != null && Time.timeScale > 0f;

        private void BeginFrame()
        {
            if (admissionFrame == Time.frameCount) return;
            admissionFrame = Time.frameCount;
            queryCount = blastCount = physicsQueriesThisFrame = 0;
        }

        private bool CameraReady(double now)
        {
            if (view != null && view.isActiveAndEnabled) return true;
            if (now < cameraSearchAt) return false;
            cameraSearchAt = now + 1d;
            view = Camera.main;
            return view != null && view.isActiveAndEnabled;
        }

        private bool Relevant(in AarisLeafSourceIndex.Source source, bool frontOnly)
        {
            if (view == null) return false;
            Vector3 offset = source.position - view.transform.position;
            if (offset.sqrMagnitude > VisibleDistance * VisibleDistance) return false;
            Vector3 rootOffset = source.root - view.transform.position;
            // The shared shock shader is unfaded only within 50 m in 3D.
            // Keep airborne-camera releases inside that same region.
            if (rootOffset.sqrMagnitude > 48f * 48f) return false;
            if (!frontOnly) return true;
            offset.y = 0f;
            Vector3 forward = view.transform.forward;
            forward.y = 0f;
            return Vector3.Dot(offset, forward) > -0.2f * Mathf.Sqrt(offset.sqrMagnitude);
        }

        private void Update()
        {
            if (!CanAdmit) return;
            BeginFrame();
            double now = Time.timeAsDouble;
            CameraReady(now);
            float relative = (float)(now - epoch);
            if (relative >= 1024f)
            {
                epoch += relative;
                gpu.Rebase(relative);
                relative = (float)(now - epoch);
            }

            int planned = 0;
            bool plannerAdmitted = false, attemptedAdmission = false;
            bool live = false;
            for (int i = 0; i < Capacity; i++)
            {
                ref Slot slot = ref slots[i];
                if (slot.state == State.Reserved)
                {
                    if (now < slot.due) continue;
                    double allowedLateness = slot.cause == Cause.Wind ? 0.45d : 0.75d;
                    if (now - slot.due > allowedLateness) { Free(i, true); continue; }
                    if (planned >= MaximumPlansPerFrame ||
                        physicsQueriesThisFrame >= MaximumPhysicsQueriesPerFrame) continue;
                    if (!attemptedAdmission)
                    {
                        attemptedAdmission = true;
                        plannerAdmitted = AarisMobileStreamingFrameGate.TryClaimOptionalModelBuild();
                    }
                    if (!plannerAdmitted) continue;
                    planned++; // failures consume the same work budget
                    if (!Release(i, now))
                    {
                        // A shared-frame budget stop retains the reservation;
                        // retry from the actual release pose next frame. The
                        // lateness deadline above still prevents a backlog.
                        if (!exhaustedPhysicsBudget) Free(i, true);
                        continue;
                    }
                }
                if (slot.state == State.Free) continue;
                float age = (float)(now - slot.releasedAt);
                if (age >= slot.flight.lifetime) { Free(i, false); continue; }
                slot.state = age < slot.flight.contactTime ? State.Airborne :
                    age < slot.flight.contactTime + AarisLeafMotion.SettleSeconds ?
                        State.Settling : State.Resting;
                live = true;
            }

            if (view != null && now >= naturalCheckAt && queryCount < MaximumQueriesPerFrame)
            {
                naturalCheckAt = now + 0.35d;
                ScheduleNatural(now);
            }
            if (gpu.IsDirty) gpu.Upload(material);
            if (boundsDirty) UpdateBounds();
            poolRenderer.enabled = live;
            if (live) material.SetFloat(AarisLeafMotion.ClockId, relative);
        }

        private void ScheduleWeather(double now)
        {
            naturalCheckAt = now + 1.5d;
            calmAt = now + 5d;
            bulletAfter = rustleAfter = now;
        }

        private int History(int treeId, double now)
        {
            int oldest = 0;
            for (int i = 0; i < HistoryCapacity; i++)
            {
                ref TreeHistory entry = ref histories[i];
                if (entry.occupied && entry.treeId == treeId)
                {
                    entry.reserve = Mathf.Min(8f, entry.reserve + (float)(now - entry.refilledAt) * 0.14f);
                    entry.refilledAt = entry.touchedAt = now;
                    return i;
                }
                if (!entry.occupied || entry.touchedAt < histories[oldest].touchedAt) oldest = i;
            }
            histories[oldest] = new TreeHistory
            {
                occupied = true, treeId = treeId, reserve = 8f,
                touchedAt = now, refilledAt = now, naturalAfter = now + 1d
            };
            return oldest;
        }

        private void ScheduleNatural(double now)
        {
            queryCount++;
            int found = sources.Query(view.transform.position, NaturalRadius, candidates);
            if (found == 0) { calmAt = now + 4d; return; }
            uint scan = ++naturalScan;
            int budget = 5;
            AarisLandscapeWind wind = AarisLandscapeWind.Active;
            for (int i = 0; i < found && budget > 0; i++)
            {
                AarisLeafSourceIndex.Source source = candidates[i];
                if (!Relevant(in source, true)) continue;
                int h = History(source.treeId, now);
                ref TreeHistory history = ref histories[h];
                if (history.sampledIn == scan) continue;
                history.sampledIn = scan;
                float gust = wind != null ? wind.Sample(source.root) : 0f;
                if (gust < 0.20f) history.gustArmed = true;
                if (!history.gustArmed || gust < 0.55f) continue;
                history.gustArmed = false;
                if (history.naturalAfter > now || history.reserve < 1f) continue;
                uint seed = Hash((uint)source.treeId, ++sequence, 0x68bc21ebu);
                int wanted = Mathf.Min(budget, 2 + (int)(Next(ref seed) * 3f));
                int admitted = 0;
                for (int n = 0; n < wanted; n++)
                {
                    int choice = PickAnchor(found, source.treeId, ref seed);
                    if (choice < 0) break;
                    if (Reserve(in candidates[choice], Cause.Wind, now + Next(ref seed) * 1.6d,
                        seed, Vector3.zero, 0f, 0d, Vector3.zero, gust, now)) admitted++;
                }
                budget -= admitted;
                history.naturalAfter = now + 4d + Next(ref seed) * 3d;
            }
            if (budget <= 0 || now < calmAt) return;
            uint calmSeed = Hash(++sequence, scan, 0x02e5be93u);
            calmAt = now + 6d + Next(ref calmSeed) * 6d;
            int start = Mathf.Min(found - 1, (int)(Next(ref calmSeed) * found));
            for (int n = 0; n < found; n++)
            {
                AarisLeafSourceIndex.Source source = candidates[(start + n) % found];
                if (!Relevant(in source, true)) continue;
                int h = History(source.treeId, now);
                if (histories[h].naturalAfter > now || histories[h].reserve < 1f) continue;
                if (Reserve(in source, Cause.Wind, now + Next(ref calmSeed) * 1.5d,
                    calmSeed, Vector3.zero, 0f, 0d, Vector3.zero, 0.25f, now))
                    histories[h].naturalAfter = now + 4d;
                break;
            }
        }

        private int PickAnchor(int count, int treeId, ref uint seed)
        {
            int selected = -1, matches = 0;
            for (int i = 0; i < count; i++)
            {
                if (candidates[i].treeId != treeId || !Relevant(in candidates[i], true)) continue;
                if (AnchorBusy(candidates[i].id)) continue;
                if (Next(ref seed) * ++matches < 1f) selected = i;
            }
            return selected;
        }

        internal static void Explosion(Vector3 position, float radius = 16f, int count = 12)
        {
            AarisFallingLeaves effect = Active;
            if (effect == null || !effect.CanAdmit || !AarisLeafMotion.Finite(position) ||
                !AarisLeafMotion.Finite(radius) || radius <= 0f || count <= 0) return;
            effect.ScheduleExplosion(position, Mathf.Clamp(radius, 1f, 24f), Mathf.Min(count, 12));
        }

        private void ScheduleExplosion(Vector3 position, float radius, int count)
        {
            double now = Time.timeAsDouble;
            BeginFrame();
            if (!CameraReady(now) || blastCount >= 2 || queryCount >= MaximumQueriesPerFrame ||
                (view.transform.position - position).sqrMagnitude >
                    (VisibleDistance + radius) * (VisibleDistance + radius)) return;
            blastCount++; queryCount++;
            int found = sources.Query(position, radius, candidates);
            float total = 0f;
            for (int i = 0; i < found; i++)
            {
                AarisLeafSourceIndex.Source source = candidates[i];
                // The spatial index is an XZ broad phase. Exposure must use
                // the same sphere as the actual shared tree-shock response.
                Vector3 delta = source.root - position;
                float proximity = Mathf.Clamp01(1f - delta.magnitude / radius);
                int h = History(source.treeId, now);
                weights[i] = Relevant(in source, false) && !AnchorBusy(source.id) && histories[h].reserve >= 1f
                    ? proximity * proximity * histories[h].reserve : 0f;
                total += weights[i];
            }
            uint seed = Hash(++sequence, (uint)Time.frameCount, 0xf8a31b09u);
            for (int i = 0; i < count && total > 0f; i++)
            {
                float pick = Next(ref seed) * total;
                int selected = -1;
                for (int j = 0; j < found; j++)
                {
                    pick -= weights[j];
                    if (pick < 0f) { selected = j; break; }
                }
                if (selected < 0) break;
                AarisLeafSourceIndex.Source source = candidates[selected];
                Vector3 away = source.root - position;
                float distance = away.magnitude;
                float proximity = Mathf.Clamp01(1f - distance / radius);
                away.y = 0f;
                away = away.sqrMagnitude > 0.0001f ? away.normalized : Vector3.right;
                Vector3 side = new Vector3(-away.z, 0f, away.x);
                Vector3 direction = (away + side * ((Next(ref seed) - 0.5f) * 0.65f)).normalized;
                bool recoil = (i & 1) != 0; // reserve both stages before either can fill the pool
                double arrival = AarisFoliageReactions.TravelDelay(source.root, position);
                double delay = recoil ? 0.38d + Next(ref seed) * 0.62d : Next(ref seed) * 0.08d;
                Vector3 impulse = recoil ? Vector3.zero :
                    direction * ((2.5f + 6.5f * proximity) * (0.85f + Next(ref seed) * 0.3f)) +
                    Vector3.up * (0.5f + 1.7f * proximity);
                bool admitted = Reserve(in source, recoil ? Cause.Recoil : Cause.Blast,
                    now + arrival + delay, Hash((uint)source.id, seed, (uint)i),
                    position, radius, now, impulse, proximity, now);
                if (!admitted)
                {
                    total -= weights[selected]; weights[selected] = 0f;
                    continue;
                }
                total -= weights[selected]; weights[selected] = 0f;
                // Deplete all entries for this tree together; multiple baked
                // hinges must not multiply its loose-leaf supply.
                int h = History(source.treeId, now);
                float remaining = histories[h].reserve;
                for (int j = 0; j < found; j++)
                    if (candidates[j].treeId == source.treeId && weights[j] > 0f)
                    {
                        float next = remaining >= 1f ? weights[j] * remaining / (remaining + 1f) : 0f;
                        total += next - weights[j]; weights[j] = next;
                    }
            }
        }

        internal static bool BulletHit(Collider collider, Vector3 hitPoint, Vector3 direction)
        {
            AarisFallingLeaves effect = Active;
            if (effect == null || !effect.CanAdmit || collider == null || collider.isTrigger ||
                collider.attachedRigidbody != null || !AarisLeafMotion.Finite(hitPoint) ||
                !AarisLeafMotion.Finite(direction) || direction.sqrMagnitude < 0.0001f) return false;
            return effect.ScheduleBullet(collider, hitPoint, direction.normalized);
        }

        private bool ScheduleBullet(Collider collider, Vector3 hitPoint, Vector3 direction)
        {
            double now = Time.timeAsDouble;
            BeginFrame();
            if (now < bulletAfter || queryCount >= MaximumQueriesPerFrame || !CameraReady(now) ||
                (view.transform.position - hitPoint).sqrMagnitude > VisibleDistance * VisibleDistance) return false;
            bool terrainTree = collider is TerrainCollider;
            if (terrainTree)
            {
                if (!Ground(hitPoint, out float y, out _, out TerrainCollider surface) ||
                    surface != collider || hitPoint.y <= y + 0.35f)
                    return false;
            }
            else if (!HasTreeAncestry(collider)) return false;
            queryCount++;
            int count = sources.Query(hitPoint, 6f, candidates);
            int nearest = -1;
            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                AarisLeafSourceIndex.Source source = candidates[i];
                if (!Relevant(in source, false) || AnchorBusy(source.id)) continue;
                Vector3 trunk = hitPoint - source.root;
                float trunkDistance = trunk.x * trunk.x + trunk.z * trunk.z;
                float trunkRadius = Mathf.Clamp(source.height * 0.045f, 0.3f, 1.1f);
                if (terrainTree && (trunkDistance > trunkRadius * trunkRadius ||
                    hitPoint.y > source.root.y + source.height * 0.92f)) continue;
                if (!terrainTree && trunkDistance > 16f) continue;
                float distance = (source.position - hitPoint).sqrMagnitude;
                if (distance >= best) continue;
                best = distance; nearest = i;
            }
            if (nearest < 0) return false;
            AarisLeafSourceIndex.Source selected = candidates[nearest];
            uint seed = Hash((uint)selected.id, ++sequence, 0x3c87ea57u);
            // Trunk hits shed from a real canopy hinge, never the bark impact.
            int wanted = best <= 9f ? 3 : 1;
            int admitted = 0;
            for (int i = 0; i < wanted; i++)
            {
                if (i > 0)
                {
                    int next = -1;
                    float nearestDistance = float.PositiveInfinity;
                    for (int j = 0; j < count; j++)
                    {
                        AarisLeafSourceIndex.Source candidate = candidates[j];
                        if (candidate.treeId != selected.treeId || AnchorBusy(candidate.id)) continue;
                        float distance = (candidate.position - hitPoint).sqrMagnitude;
                        if (distance < nearestDistance && distance <= 16f)
                        { nearestDistance = distance; next = j; }
                    }
                    if (next < 0) break;
                    selected = candidates[next];
                }
                Vector3 impulse = best <= 9f
                    ? direction * (1.7f + Next(ref seed) * 1.3f) + Vector3.up * 0.45f
                    : Vector3.zero;
                if (Reserve(in selected, Cause.Bullet, now + 0.03d + Next(ref seed) * 0.12d,
                    seed, Vector3.zero, 0f, 0d, impulse, best <= 9f ? 0.6f : 0.25f, now)) admitted++;
            }
            if (admitted > 0) bulletAfter = now + 0.18d;
            return admitted > 0;
        }

        private bool HasTreeAncestry(Collider collider)
        {
            if (collider.GetComponentInParent<Tree>() != null) return true;
            LODGroup lod = collider.GetComponentInParent<LODGroup>();
            if (lod == null) return false;
            Renderer renderer = lod.GetComponentInChildren<Renderer>();
            Material candidate = renderer != null ? renderer.sharedMaterial : null;
            return candidate != null && treeShader != null && candidate.shader == treeShader;
        }

        private bool Reserve(in AarisLeafSourceIndex.Source source, Cause cause, double due,
            uint seed, Vector3 blast, float radius, double blastTime, Vector3 impulse,
            float intensity, double now)
        {
            if (AnchorBusy(source.id)) return false;
            int history = History(source.treeId, now);
            if (histories[history].reserve < 1f) return false;
            int index = Acquire(now);
            if (index < 0) return false;
            histories[history].reserve -= 1f;
            slots[index] = new Slot
            {
                state = State.Reserved, cause = cause, anchorId = source.id, treeId = source.treeId,
                seed = seed, due = due, blast = blast, radius = radius, blastStartedAt = blastTime,
                impulse = impulse, intensity = Mathf.Clamp01(intensity)
            };
            return true;
        }

        private bool AnchorBusy(int anchorId)
        {
            for (int i = 0; i < Capacity; i++)
                if (slots[i].state != State.Free && slots[i].anchorId == anchorId) return true;
            return false;
        }

        private int Acquire(double now)
        {
            int recyclable = -1;
            for (int i = 0; i < Capacity; i++)
            {
                ref Slot slot = ref slots[i];
                if (slot.state == State.Free) return i;
                if (slot.state == State.Reserved) continue;
                double age = now - slot.releasedAt;
                if (age >= slot.flight.lifetime) { Free(i, false); return i; }
                if (slot.state != State.Resting || age < slot.flight.contactTime + 0.5f) continue;
                bool faded = slot.flight.lifetime - age <= 0.35d;
                bool hidden = view != null && Vector3.Dot(view.transform.forward,
                    slot.flight.contactPosition - view.transform.position) < 0f;
                if (faded || hidden) recyclable = i;
            }
            if (recyclable >= 0) Free(recyclable, false);
            return recyclable;
        }

        private bool Release(int index, double now)
        {
            exhaustedPhysicsBudget = false;
            ref Slot slot = ref slots[index];
            if (!sources.TryGet(slot.anchorId, out AarisLeafSourceIndex.Source source) ||
                source.treeId != slot.treeId || !Relevant(in source, false)) return false;
            AarisFoliageReactions.CurrentMotion(source.position, source.root, source.height,
                out Vector3 origin, out Vector3 branchVelocity);
            if (slot.radius > 0f && !Exposed(slot.blast, origin)) return false;
            uint seed = slot.seed;
            AarisLandscapeWind wind = AarisLandscapeWind.Active;
            Vector3 terminal = wind != null ? wind.CarryVelocity(source.position) : Vector3.zero;
            Vector2 horizontal = Vector2.ClampMagnitude(new Vector2(terminal.x, terminal.z), 1.65f);
            terminal = new Vector3(horizontal.x, -(1.1f + Next(ref seed) * 0.45f), horizontal.y);
            Vector3 initial = branchVelocity + slot.impulse;
            if (slot.cause == Cause.Wind && wind != null)
            {
                // Native Terrain SpeedTree's per-instance constants are not
                // available on the CPU. Emerge within the authored canopy with
                // gentle inherited carry; do not invent an exact hinge pose.
                initial += wind.Direction * (0.12f + wind.Sample(source.root) * 0.22f);
            }
            initial += new Vector3((Next(ref seed) - 0.5f) * 0.16f, -0.03f,
                (Next(ref seed) - 0.5f) * 0.16f);
            AarisLeafMotion.Flight flight = AarisLeafMotion.Create(origin, initial, terminal,
                source.normal, source.uvRect, seed);
            if (!PlanContact(ref flight)) return false;
            flight.lifetime = flight.contactTime + 2.2f + Next(ref seed) * 1.2f;
            if (!gpu.Set(index, in flight, (float)(now - epoch))) return false;
            slot.flight = flight;
            slot.bounds = AarisLeafMotion.ConservativeBounds(in flight);
            slot.releasedAt = now;
            slot.state = State.Airborne;
            boundsDirty = true;
            if (slot.cause != Cause.Wind && now >= rustleAfter)
            {
                rustleAfter = now + 0.3d;
                AarisAudioDirector.FoliageRelease(origin, 0.2f + slot.intensity * 0.3f);
            }
            return true;
        }

        private bool Ground(Vector3 point, out float height, out Vector3 normal, out TerrainCollider collider)
        {
            height = 0f; normal = Vector3.up; collider = null;
            if (!AarisLeafMotion.Finite(point)) return false;
            for (int i = 0; i < groundCount; i++)
            {
                GroundTile tile = groundTiles[i];
                if (tile.terrain == null || !tile.terrain.isActiveAndEnabled || tile.data == null ||
                    tile.collider == null || !tile.collider.enabled) continue;
                float u = (point.x - tile.origin.x) / tile.size.x;
                float v = (point.z - tile.origin.z) / tile.size.z;
                if (u < 0f || u > 1f || v < 0f || v > 1f) continue;
                // The height field still has samples where a native terrain
                // hole removes its surface. Check the real holes cell without
                // allocating a GetHoles array; this also guards the footprint.
                int resolution = tile.data.holesResolution;
                if (resolution <= 0 || tile.data.IsHole(
                    Mathf.Clamp((int)(u * resolution), 0, resolution - 1),
                    Mathf.Clamp((int)(v * resolution), 0, resolution - 1))) return false;
                height = tile.data.GetInterpolatedHeight(u, v) + tile.origin.y;
                normal = tile.data.GetInterpolatedNormal(u, v);
                collider = tile.collider;
                return AarisLeafMotion.Finite(height) && AarisLeafMotion.Finite(normal) && normal.y > 0.70f;
            }
            return false;
        }

        private bool PlanContact(ref AarisLeafMotion.Flight flight)
        {
            if (!Ground(flight.origin, out float ground, out _, out _) ||
                flight.origin.y <= ground + 0.35f) return false;
            float previousTime = 0f;
            Vector3 previous = flight.origin;
            float cardRadius = AarisLeafMotion.CardRadius(in flight);
            for (int sample = 1; sample <= PathSteps; sample++)
            {
                float fraction = (float)sample / PathSteps;
                // Extra temporal detail during the initial radial kick. Later
                // motion approaches a straight terminal drift; conservative
                // segment envelopes still include the full flutter excursion.
                float time = AarisLeafMotion.MaximumFlightTime * fraction * fraction;
                Vector3 point = AarisLeafMotion.EvaluateUnconstrained(in flight, time);
                if (!Ground(point, out ground, out _, out _) ||
                    (new Vector2(point.x - flight.origin.x, point.z - flight.origin.z)).sqrMagnitude > 45f * 45f)
                    return false;
                if (point.y <= ground + ContactClearance)
                {
                    float low = previousTime, high = time;
                    for (int n = 0; n < 10; n++)
                    {
                        float middle = (low + high) * 0.5f;
                        Vector3 q = AarisLeafMotion.EvaluateUnconstrained(in flight, middle);
                        if (!Ground(q, out float sampleHeight, out _, out _)) return false;
                        if (q.y > sampleHeight + ContactClearance) low = middle; else high = middle;
                    }
                    float contactTime = (low + high) * 0.5f;
                    Vector3 contact = AarisLeafMotion.EvaluateUnconstrained(in flight, contactTime);
                    if (!Ground(contact, out float y, out Vector3 normal, out _)) return false;
                    // Keep the evaluated endpoint exactly: the small clearance
                    // is solved into contact time, never a lateral snap afterward.
                    if (Mathf.Abs(contact.y - y - ContactClearance) > 0.004f ||
                        contactTime < 0.35f || !PlanarPatch(contact, normal, cardRadius)) return false;
                    if (!ClearSegment(in flight, previous, contact, previousTime, contactTime)) return false;
                    flight.contactTime = contactTime;
                    flight.contactPosition = contact;
                    flight.contactNormal = normal;
                    return AarisLeafMotion.Valid(in flight);
                }
                if (!ClearSegment(in flight, previous, point, previousTime, time)) return false;
                previousTime = time; previous = point;
            }
            return false;
        }

        private bool PlanarPatch(Vector3 contact, Vector3 normal, float radius)
        {
            // The shader's final settling plane is permitted only on a small,
            // smooth native terrain patch. Unsupported ledges/roofs are skipped.
            for (int i = 0; i < 8; i++)
            {
                float angle = i * (Mathf.PI * 0.25f);
                Vector3 q = contact + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                if (!Ground(q, out float y, out Vector3 n, out _)) return false;
                float planeY = contact.y - (normal.x * (q.x - contact.x) +
                    normal.z * (q.z - contact.z)) / normal.y;
                if (y > planeY - 0.008f || planeY - y > 0.055f || Vector3.Dot(n, normal) < 0.97f)
                    return false;
            }
            return true;
        }

        private bool ClearSegment(in AarisLeafMotion.Flight flight, Vector3 start, Vector3 end,
            float startTime, float endTime)
        {
            Vector3 delta = end - start;
            float length = delta.magnitude;
            if (length < 0.0001f) return true;
            if (!TryPhysicsQuery()) return false;
            float dt = endTime - startTime;
            float denominator = 1f + flight.drag * startTime;
            float accelerationBound = 2f * flight.drag *
                (flight.initialVelocity - flight.terminalVelocity).magnitude /
                (denominator * denominator * denominator);
            float radius = AarisLeafMotion.CardRadius(in flight) +
                2f * AarisLeafMotion.MaxHorizontalDeviation(in flight) + accelerationBound * dt * dt * 0.125f;
            int count = Physics.SphereCastNonAlloc(start, radius, delta / length,
                hitBuffer, length, WorldMask, QueryTriggerInteraction.Ignore);
            if (count >= hitBuffer.Length) return false;
            bool nearGround = false, initialTerrainOverlap = false;
            for (int i = 0; i < count; i++)
            {
                Collider hit = hitBuffer[i].collider;
                if (hit == null) continue;
                if (!(hit is TerrainCollider)) return false;
                // An initial overlap has no trustworthy contact point (Unity
                // may return world zero). Resolve it with a separate enclosing
                // sweep; never classify that fabricated point as terrain.
                if (hitBuffer[i].distance <= 0.0001f)
                { initialTerrainOverlap = true; continue; }
                // Unity can attribute a native painted-tree collision to its
                // TerrainCollider. A hit above the sampled terrain is trunk
                // geometry, not permission to sweep through it near landing.
                Vector3 point = hitBuffer[i].point;
                if (!Ground(point, out float y, out _, out _) || point.y > y + 0.12f)
                    return false;
                nearGround = true;
            }
            if (initialTerrainOverlap)
            {
                if (!ResolveTerrainOverlap(start, end, radius)) return false;
                nearGround = true;
            }
            // The endpoint keeps a clearance above the surface, including the
            // landing segment. A centreline hit means an unresolved earlier
            // ridge/thin feature; the sampled endpoint cannot prove it clear.
            if (nearGround)
            {
                if (!TryPhysicsQuery()) return false;
                count = Physics.RaycastNonAlloc(start, delta / length, hitBuffer,
                    length, WorldMask, QueryTriggerInteraction.Ignore);
                if (count > 0) return false;
            }
            return true;
        }

        // Pure geometry helper kept separately so its enclosing-volume contract
        // can be checked without relying on a native collision result.
        internal static void ContactOverlapPrism(Vector3 start, Vector3 end, float radius,
            out Vector3 center, out Vector3 halfExtents, out float distance)
        {
            Vector3 minimum = Vector3.Min(start, end) - Vector3.one * radius;
            Vector3 maximum = Vector3.Max(start, end) + Vector3.one * radius;
            center = (minimum + maximum) * 0.5f;
            halfExtents = (maximum - minimum) * 0.5f;
            const float thinHalfHeight = 0.01f, topClearance = 0.02f;
            halfExtents.y = thinHalfHeight;
            center.y = maximum.y + topClearance + thinHalfHeight;
            distance = maximum.y + topClearance - minimum.y;
        }

        private bool ResolveTerrainOverlap(Vector3 start, Vector3 end, float radius)
        {
            if (!TryPhysicsQuery()) return false;
            // The wide horizontal flutter envelope must not be shrunk just to
            // avoid touching the floor. Sweep a thin box down the complete AABB
            // of the original sphere capsule instead. Its swept prism contains
            // every point in that capsule, while starting above its top gives
            // ordinary ground a real contact point rather than an overlap zero.
            ContactOverlapPrism(start, end, radius, out Vector3 center,
                out Vector3 halfExtents, out float distance);
            int count = Physics.BoxCastNonAlloc(center, halfExtents, Vector3.down,
                hitBuffer, Quaternion.identity, distance, WorldMask, QueryTriggerInteraction.Ignore);
            if (count <= 0 || count >= hitBuffer.Length) return false;
            bool supported = false;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hitBuffer[i];
                if (hit.collider == null) continue;
                if (!(hit.collider is TerrainCollider) || hit.distance <= 0.0001f ||
                    !AarisLeafMotion.Finite(hit.distance)) return false;
                // Preserve painted-tree obstruction checks even when Unity
                // reports the tree as part of its owning TerrainCollider.
                if (!Ground(hit.point, out float y, out _, out TerrainCollider surface) ||
                    surface != hit.collider || hit.point.y > y + 0.12f) return false;
                supported = true;
            }
            return supported;
        }

        private bool Exposed(Vector3 blast, Vector3 anchor)
        {
            Vector3 delta = anchor - blast;
            float distance = delta.magnitude;
            if (distance < 0.05f) return true;
            if (!TryPhysicsQuery()) return false;
            int count = Physics.RaycastNonAlloc(blast, delta / distance, hitBuffer,
                Mathf.Max(0f, distance - 0.08f), WorldMask, QueryTriggerInteraction.Ignore);
            return count == 0;
        }

        private bool TryPhysicsQuery()
        {
            if (physicsQueriesThisFrame >= MaximumPhysicsQueriesPerFrame)
            {
                exhaustedPhysicsBudget = true;
                return false;
            }
            // Visibility and path/ground refinement share one frame budget,
            // including failed plans; two releases can never issue 80 casts.
            physicsQueriesThisFrame++;
            return true;
        }

        private void Free(int index, bool refundReservation)
        {
            Slot previous = slots[index];
            if (refundReservation && previous.state == State.Reserved)
                for (int i = 0; i < HistoryCapacity; i++)
                    if (histories[i].occupied && histories[i].treeId == previous.treeId)
                    {
                        histories[i].reserve = Mathf.Min(8f, histories[i].reserve + 1f);
                        break;
                    }
            slots[index] = default;
            gpu.Clear(index);
            boundsDirty = true;
        }

        private void UpdateBounds()
        {
            bool found = false;
            Bounds union = new Bounds(transform.position, Vector3.one);
            for (int i = 0; i < Capacity; i++)
            {
                if (slots[i].state == State.Free || slots[i].state == State.Reserved) continue;
                if (!found) { union = slots[i].bounds; found = true; }
                else union.Encapsulate(slots[i].bounds);
            }
            if (found) poolRenderer.bounds = union;
            boundsDirty = false;
        }

        private void ClearPool()
        {
            for (int i = 0; i < Capacity; i++) Free(i, true);
            if (poolRenderer != null) poolRenderer.enabled = false;
            if (material != null) gpu.Upload(material);
            ScheduleWeather(Time.timeAsDouble);
        }

        private void OnApplicationPause(bool paused)
        {
            suspended = paused;
            // Releasing a backlog on return would create a leaf shower and a
            // query spike. The optional pool is empty on either transition.
            ClearPool();
        }

        private void OnDisable()
        {
            if (loading != null) { StopCoroutine(loading); loading = null; }
            ClearPool();
        }

        private void OnDestroy()
        {
            if (Active == this) Active = null;
            if (poolMesh != null) Destroy(poolMesh);
            if (material != null) Destroy(material);
            sources = null;
        }

        private static uint Hash(uint a, uint b, uint c)
        {
            uint value = a * 0x9e3779b9u ^ (b + 0x85ebca6bu);
            value ^= value >> 16; value *= 0x7feb352du;
            value ^= c * 0x846ca68bu; value ^= value >> 15;
            value *= 0x846ca68bu; value ^= value >> 16;
            return value == 0u ? 0x6d2b79f5u : value;
        }

        private static float Next(ref uint state)
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            return (state & 0x00ffffffu) * (1f / 16777216f);
        }
    }
}
