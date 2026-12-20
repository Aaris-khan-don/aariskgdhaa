using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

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
        private const int MaximumQueriesPerFrame = 2;
        private const int MaximumPhysicsQueriesPerFrame = 40;
        private const float VisibleDistance = 42f;
        private const float ContactClearance = 0.025f;
        private const float FlightLookahead = 0.20f;
        private const int CombatReserve = 8;
        private const int MaxWindLeaves = 10;
        private const int QuietFlightTarget = 5;
        private const int WorldMask = Physics.DefaultRaycastLayers & ~(1 << 8);
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");

        private enum State : byte { Free, Reserved, Airborne, Resting }
        private enum Cause : byte { Wind, Blast, Recoil, Bullet, RivalBullet }

        private struct Slot
        {
            internal State state;
            internal Cause cause;
            internal int anchorId, treeId;
            internal uint seed;
            internal double due, deadline;
            internal double behindViewSince;
            internal Vector3 blast, impulse;
            internal float radius, intensity, age, checkedUntil;
            internal AarisLeafMotion.Flight flight;
            internal AarisLeafMotion.Carry carry;
            internal Vector3 flow, position;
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
        private int lastHistoryIndex;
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
        private MeshRenderer leafBatch;
        private Camera view;
        private Coroutine loading;
        private int firstFlightSlot, cameraSearchFrame = -1;
        private int playerShotFrame = -1, rivalShotFrame = -1;
        private double rivalScanAfter;
        private Vector3 rivalStart, rivalDirection;
        private float rivalSpan;
        private int groundCount, admissionFrame = -1, queryCount, blastCount, physicsQueriesThisFrame;
        private int landingPlansThisFrame;
        private uint sequence = 1, naturalScan;
        private double lastStepAt, cameraSearchAt, naturalCheckAt, calmAt, bulletAfter, bulletScanAfter;
        private bool ready, unavailable, suspended, exhaustedPhysicsBudget;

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
            lastStepAt = AarisFoliageReactions.Now;
            ScheduleWeather(lastStepAt);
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
                    "Foliage/leaf_sources", AarisMobileStreamingFrameGate.Work.LeafPool);
                if (request == null) yield return null;
            }
            if (!isActiveAndEnabled) yield break;
            yield return request;
            TextAsset indexAsset = request.asset as TextAsset;
            if (indexAsset == null) { MarkUnavailable(); yield break; }
            while (isActiveAndEnabled && !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.LeafPool))
                yield return null;
            if (!isActiveAndEnabled) yield break;
            AarisLeafSourceIndex.Reader reader;
            bool finished;
            using (new AarisMobileStreamingFrameGate.WorkTimer(AarisMobileStreamingFrameGate.Work.LeafPool))
            {
                reader = new AarisLeafSourceIndex.Reader(indexAsset.bytes);
                finished = reader.Step();
            }
            // The reader owns its copy. Do not keep the native asset or its
            // request rooted throughout validation and material admission.
            request = null;
            indexAsset = null;
            while (!finished)
            {
                yield return null;
                if (AarisMobileStreamingFrameGate.IsInteractionFrame ||
                    AarisMobileStreamingFrameGate.UnusedAssetCleanupInProgress) continue;
                finished = reader.Step(AarisMobileStreamingFrameGate.LateFrameBusy);
            }
            sources = reader.Result;
            if (sources == null) { MarkUnavailable(); yield break; }
            yield return null;

            // The authored resource carries the atlas and keeps the
            // instancing variant discoverable during player shader stripping.
            request = null;
            while (isActiveAndEnabled && request == null)
            {
                request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Material>(
                    "Foliage/falling_leaf_instanced", AarisMobileStreamingFrameGate.Work.LeafPool);
                if (request == null) yield return null;
            }
            if (!isActiveAndEnabled) yield break;
            yield return request;
            Material template = request.asset as Material;
            if (template == null || !template.shader.isSupported || template.GetTexture(BaseMapId) == null)
            {
                MarkUnavailable();
                yield break;
            }
            while (isActiveAndEnabled && !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.LeafPool))
                yield return null;
            if (!isActiveAndEnabled) yield break;

            using (new AarisMobileStreamingFrameGate.WorkTimer(AarisMobileStreamingFrameGate.Work.LeafPool))
            {
                CacheGroundTiles();
                if (groundCount == 0) { MarkUnavailable(); yield break; }
                CreateLeafMesh(template);
            }
            lastStepAt = AarisFoliageReactions.Now;
            ScheduleWeather(lastStepAt);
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

        private void CreateLeafMesh(Material template)
        {
            // One persistent draw for every live leaf. UV1 indexes the same
            // flight buffer in forward and depth passes. Empty slots clip in
            // the vertex shader, so no mesh or index upload is needed per frame.
            var vertices = new Vector3[Capacity * 4];
            var uv = new Vector2[vertices.Length];
            var indices = new Vector2[vertices.Length];
            var triangles = new int[Capacity * 6];
            for (int i = 0; i < Capacity; i++)
            {
                int v = i * 4, t = i * 6;
                uv[v] = Vector2.zero;
                uv[v + 1] = Vector2.up;
                uv[v + 2] = Vector2.one;
                uv[v + 3] = Vector2.right;
                for (int j = v; j < v + 4; j++)
                {
                    vertices[j] = uv[j] - Vector2.one * .5f;
                    indices[j] = new Vector2(i, 0f);
                }
                triangles[t] = triangles[t + 3] = v;
                triangles[t + 1] = triangles[t + 5] = v + 2;
                triangles[t + 2] = v + 1;
                triangles[t + 4] = v + 3;
            }
            poolMesh = new Mesh { name = "Aaris Leaf Canopy", vertices = vertices, uv = uv,
                uv2 = indices, triangles = triangles };
            poolMesh.UploadMeshData(true);
            material = new Material(template) { name = "Aaris Falling Leaves Runtime", enableInstancing = false };
            var batch = new GameObject("Aaris Falling Leaves") { layer = gameObject.layer };
            batch.transform.SetParent(transform, false);
            batch.AddComponent<MeshFilter>().sharedMesh = poolMesh;
            leafBatch = batch.AddComponent<MeshRenderer>();
            leafBatch.enabled = false;
            leafBatch.sharedMaterial = material;
            leafBatch.shadowCastingMode = ShadowCastingMode.Off;
            leafBatch.lightProbeUsage = LightProbeUsage.Off;
            leafBatch.reflectionProbeUsage = ReflectionProbeUsage.Off;
            leafBatch.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            gpu.Upload(material);
        }

        private bool CanAdmit => ready && isActiveAndEnabled && !suspended &&
            sources != null && Time.timeScale > 0f;

        private void BeginFrame()
        {
            if (admissionFrame == Time.frameCount) return;
            admissionFrame = Time.frameCount;
            queryCount = blastCount = physicsQueriesThisFrame = landingPlansThisFrame = 0;
        }

        private bool CameraReady(double now)
        {
            if (view != null && view.isActiveAndEnabled && view.CompareTag("MainCamera")) return true;
            if (cameraSearchFrame == Time.frameCount || (view == null && now < cameraSearchAt)) return false;
            cameraSearchFrame = Time.frameCount;
            view = Camera.main;
            bool hasView = view != null && view.isActiveAndEnabled;
            cameraSearchAt = hasView ? now : now + 1d;
            return hasView;
        }

        private static bool InRange(in AarisLeafSourceIndex.Source source, Vector3 eye)
        {
            // Inside the fully weighted portion of the shared canopy motion.
            return (source.position - eye).sqrMagnitude <= VisibleDistance * VisibleDistance &&
                (source.root - eye).sqrMagnitude <= 48f * 48f;
        }

        private bool Relevant(in AarisLeafSourceIndex.Source source) =>
            view != null && InRange(in source, view.transform.position);

        // Select a fall corridor, not just an on-screen point. A high branch
        // above the frame can still drop a leaf into view. Compact once per
        // weather scan instead of reading native transforms per tree/card.
        internal static bool InFallCorridor(Vector3 offset, Vector3 ahead, float tangent)
        {
            float depth = Vector3.Dot(offset, ahead);
            float across = Mathf.Abs(offset.x * ahead.z - offset.z * ahead.x);
            // Height is deliberately ignored: an overhead branch can shed
            // a leaf into the frame even when its source is above the view.
            return depth >= -1.5f && across <= 2f + Mathf.Max(0f, depth) * tangent;
        }

        internal static bool InCameraFrustum(Vector3 offset, Vector3 forward, Vector3 right,
            Vector3 up, float verticalTangent, float horizontalTangent)
        {
            float depth = Vector3.Dot(offset, forward);
            // Include the card and flutter envelope and a little edge hysteresis.
            // Use the pitched and rolled camera basis, not horizontal bearing:
            // a high rear leaf can still be visible while the player looks up.
            float positiveDepth = Mathf.Max(0f, depth);
            return depth >= -1f &&
                Mathf.Abs(Vector3.Dot(offset, right)) <= 1f + positiveDepth * horizontalTangent &&
                Mathf.Abs(Vector3.Dot(offset, up)) <= 1f + positiveDepth * verticalTangent;
        }

        internal static bool RetireBehindView(Vector3 offset, Vector3 ahead, double now,
            bool inView, ref double behindSince)
        {
            // Keep nearby/overhead leaves for a look upward. A brief camera
            // turn must not erase a fall; only clear, sustained rear views
            // may return an ambient card to the existing capped pool.
            bool behind = !inView && offset.x * offset.x + offset.z * offset.z > 16f &&
                Vector3.Dot(offset, ahead) < -3f;
            if (!behind) { behindSince = -1d; return false; }
            if (behindSince < 0d) { behindSince = now; return false; }
            return now - behindSince >= 1.2d;
        }

        private int WindCandidates(Vector3 eye, Vector3 ahead, Vector3 look,
            Vector3 right, Vector3 up, float verticalTangent, float tangent)
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            float renderHeight = view.scaledPixelHeight * (pipeline != null ? pipeline.renderScale : 1f);
            float radius = AarisLeafMotion.WindSourceRadius(renderHeight, verticalTangent);
            int found = sources.Query(eye, radius, candidates);
            int count = 0;
            for (int i = 0; i < found; i++)
            {
                ref readonly AarisLeafSourceIndex.Source source = ref candidates[i];
                if (!InRange(in source, eye)) continue;
                Vector3 offset = source.position - eye;
                // The grid ranks tree roots. Check the actual branch as well.
                if (offset.x * offset.x + offset.z * offset.z > radius * radius) continue;
                // Allow a little drift into frame and overhead releases.
                if (!InFallCorridor(offset, ahead, tangent) &&
                    !InCameraFrustum(offset, look, right, up, verticalTangent, tangent)) continue;
                candidates[count++] = source;
            }
            return count;
        }

        private void Update()
        {
            if (!ready) return;
            BeginFrame();
            double now = AarisFoliageReactions.Now;
            float dt = AarisLandscapeWind.SafeStep((float)(now - lastStepAt));
            lastStepAt = now;
            CameraReady(now);

            if (CanAdmit)
            {
                // Keep active paths moving before spending the shared physics
                // budget on new leaves. Staggering releases also staggers casts.
                int resumeAt = -1;
                for (int offset = 0; offset < Capacity; offset++)
                {
                    int i = (firstFlightSlot + offset) % Capacity;
                    if (slots[i].state < State.Airborne) continue;
                    StepLeaf(i, dt);
                    if (resumeAt < 0 && slots[i].state == State.Airborne &&
                        !slots[i].flight.touchesGround && slots[i].age >= slots[i].checkedUntil)
                        resumeAt = i;
                }
                // Give the first uncertified continuation first access to the next frame's casts.
                firstFlightSlot = resumeAt >= 0 ? resumeAt : (firstFlightSlot + 1) % Capacity;
                ReleaseDue(now);
                if (view != null && now >= naturalCheckAt && queryCount < MaximumQueriesPerFrame &&
                    !DeferWind(now, naturalCheckAt))
                {
                    naturalCheckAt = now + 0.35d;
                    ScheduleNatural(now);
                }
            }
            DrawLeaves();
        }

        // Defer new ambient work on turns, interaction, streaming and
        // physics catch-up frames. Keep the original deadline so the wait
        // stays bounded to 150 ms plus one step, even under sustained load.
        private static bool DeferWind(double now, double due) =>
            now < due + .15d && AarisMobileStreamingFrameGate.PaceOptionalWork &&
            (AarisMobileStreamingFrameGate.CameraTurning || AarisMobileStreamingFrameGate.LateFrameBusy);

        private void ReleaseDue(double now)
        {
            for (int i = 0; i < Capacity; i++)
                if (slots[i].state == State.Reserved && now > slots[i].deadline) Free(i, true);

            if (physicsQueriesThisFrame >= MaximumPhysicsQueriesPerFrame) return;
            int next = NextRelease(now);
            const AarisMobileStreamingFrameGate.Work work = AarisMobileStreamingFrameGate.Work.LeafPool;
            if (next < 0 || !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true)) return;
            using (new AarisMobileStreamingFrameGate.WorkTimer(work))
            {
                for (int planned = 0; planned < MaximumPlansPerFrame; planned++)
                {
                    if (planned > 0)
                    {
                        if (physicsQueriesThisFrame >= MaximumPhysicsQueriesPerFrame) return;
                        next = NextRelease(now);
                        if (next < 0 || (AarisMobileStreamingFrameGate.PaceOptionalWork &&
                            AarisMobileStreamingFrameGate.RemainingWorkMs(true) <
                            AarisMobileStreamingFrameGate.EstimateMs(work))) return;
                    }
                    if (!Release(next, now))
                    {
                        if (exhaustedPhysicsBudget) return;
                        Free(next, true);
                    }
                }
            }
        }

        private int NextRelease(double now)
        {
            int next = -1;
            for (int i = 0; i < Capacity; i++)
            {
                ref Slot slot = ref slots[i];
                if (slot.state != State.Reserved || now < slot.due) continue;
                if (slot.cause == Cause.Wind && DeferWind(now, slot.due)) continue;
                if (next < 0 || ReleasePriority(slot.cause) < ReleasePriority(slots[next].cause) ||
                    ReleasePriority(slot.cause) == ReleasePriority(slots[next].cause) &&
                    slot.due < slots[next].due)
                    next = i;
            }
            return next;
        }

        private static int ReleasePriority(Cause cause) =>
            cause == Cause.Blast ? 0 : cause == Cause.Recoil ? 1 : cause == Cause.Bullet ? 2 : 3;

        private void DrawLeaves()
        {
            if (leafBatch == null) return;
            bool visible = false;
            Bounds bounds = default;
            if (view != null && view.isActiveAndEnabled)
            {
                for (int i = 0; i < Capacity; i++)
                {
                    if (slots[i].state < State.Airborne) continue;
                    if (visible) bounds.Encapsulate(slots[i].position);
                    else bounds = new Bounds(slots[i].position, Vector3.zero);
                    visible = true;
                }
            }
            if (visible)
            {
                gpu.Upload(material);
                // Shader motion is in world coordinates. Include contact
                // lift and a fully tilted card at the edge of the frustum.
                bounds.Expand(.8f);
                leafBatch.bounds = bounds;
            }
            if (leafBatch.enabled != visible) leafBatch.enabled = visible;
        }

        private void ScheduleWeather(double now)
        {
            naturalCheckAt = now + 0.35d;
            calmAt = naturalCheckAt;
            bulletAfter = bulletScanAfter = now;
        }

        private int History(int treeId, double now)
        {
            // Nearby anchors often share a tree. A second lookup at this same
            // instant cannot add reserve. Check the live slot even after a reset.
            ref readonly TreeHistory recent = ref histories[lastHistoryIndex];
            if (recent.occupied && recent.treeId == treeId && recent.refilledAt == now)
                return lastHistoryIndex;

            int oldest = 0;
            for (int i = 0; i < HistoryCapacity; i++)
            {
                ref TreeHistory entry = ref histories[i];
                if (entry.occupied && entry.treeId == treeId)
                {
                    entry.reserve = Mathf.Min(8f, entry.reserve + (float)(now - entry.refilledAt) * 0.32f);
                    entry.refilledAt = entry.touchedAt = now;
                    lastHistoryIndex = i;
                    return i;
                }
                if (!entry.occupied || entry.touchedAt < histories[oldest].touchedAt) oldest = i;
            }
            histories[oldest] = new TreeHistory
            {
                occupied = true, treeId = treeId, reserve = 8f,
                touchedAt = now, refilledAt = now, naturalAfter = now, gustArmed = true
            };
            lastHistoryIndex = oldest;
            return oldest;
        }

        private void ScheduleNatural(double now)
        {
            AarisLandscapeWind wind = AarisLandscapeWind.Active;
            if (wind == null || !wind.IsBlowing || wind.Strength < .1f) return;
            int remaining = MaxWindLeaves;
            int flying = 0;
            Transform cameraPose = view.transform;
            Vector3 eye = cameraPose.position;
            Vector3 look = cameraPose.forward;
            Vector3 right = cameraPose.right, up = cameraPose.up;
            Vector3 ahead = look;
            ahead.y = 0f;
            ahead.Normalize();
            float verticalTangent = Mathf.Tan(view.fieldOfView * .5f * Mathf.Deg2Rad);
            float tangent = verticalTangent * view.aspect;
            for (int i = 0; i < Capacity; i++)
            {
                ref Slot leaf = ref slots[i];
                if (leaf.state == State.Free || leaf.cause != Cause.Wind) continue;
                Vector3 offset = leaf.position - eye;
                bool inView = InCameraFrustum(offset, look, right, up, verticalTangent, tangent);
                // Recycle leaves left behind by a moving camera. Resting
                // cards still count towards the hard cap, not airborne density.
                if (leaf.state != State.Reserved &&
                    (offset.sqrMagnitude > VisibleDistance * VisibleDistance ||
                        RetireBehindView(offset, ahead, now, inView, ref leaf.behindViewSince)))
                {
                    Free(i, false);
                    continue;
                }
                // A stationary camera turn can leave the quiet leaves
                // behind us. They retain their grace period but cannot make
                // the newly visible canopy appear empty for their whole fall.
                if (leaf.state != State.Resting && (inView || InFallCorridor(offset, ahead, tangent))) flying++;
                remaining--;
            }
            if (remaining <= 0) return;
            queryCount++;
            int found = WindCandidates(eye, ahead, look, right, up, verticalTangent, tangent);
            if (found == 0) return;
            uint scan = ++naturalScan;
            int budget = Mathf.Min(4, remaining);
            for (int i = 0; i < found && budget > 0; i++)
            {
                ref readonly AarisLeafSourceIndex.Source source = ref candidates[i];
                int h = History(source.treeId, now);
                ref TreeHistory history = ref histories[h];
                if (history.sampledIn == scan) continue;
                history.sampledIn = scan;
                float gust = wind.Sample(source.root) * Mathf.Min(1.35f, wind.Strength);
                if (gust < 0.16f) history.gustArmed = true;
                if (!history.gustArmed || gust < 0.36f) continue;
                if (history.naturalAfter > now || history.reserve < 1f) continue;
                uint seed = Hash((uint)source.treeId, ++sequence, 0x68bc21ebu);
                int wanted = Mathf.Min(budget, gust > .65f ? 3 : 2);
                int admitted = 0;
                for (int n = 0; n < wanted; n++)
                {
                    int choice = PickAnchor(found, source.treeId, ref seed);
                    if (choice < 0) break;
                    if (Reserve(in candidates[choice], Cause.Wind, now + n * .28d + Next(ref seed) * .24d,
                        seed, Vector3.zero, 0f, 0d, Vector3.zero, gust, now)) admitted++;
                }
                if (admitted == 0) continue;
                history.gustArmed = false;
                budget -= admitted;
                flying += admitted;
                calmAt = now + 1.6d;
                history.naturalAfter = now + 2.5d + Next(ref seed) * 1.5d;
            }
            if (budget <= 0 || now < calmAt || flying >= QuietFlightTarget) return;
            uint calmSeed = Hash(++sequence, scan, 0x02e5be93u);
            // Quiet wind releases a staggered pair into the view, then waits.
            // Low branches reach eye level first while walking under a tree.
            int wantedCalm = Mathf.Min(2, Mathf.Min(budget, QuietFlightTarget - flying));
            int first = -1, second = -1;
            float best = float.PositiveInfinity, runnerUp = float.PositiveInfinity;
            for (int i = 0; i < found; i++)
            {
                ref AarisLeafSourceIndex.Source candidate = ref candidates[i];
                Vector3 offset = candidate.position - eye;
                // Prefer lower, visible anchors over nearer ones that
                // are above the lens. Keep overhead fallback for walk-under views.
                float score = offset.x * offset.x + offset.z * offset.z +
                    1.5f * offset.y * offset.y + Next(ref calmSeed) * 16f;
                if (!InCameraFrustum(offset, look, right, up, verticalTangent, tangent)) score += 100f;
                if (score >= runnerUp) continue;
                int h = History(candidate.treeId, now);
                if (histories[h].naturalAfter > now || histories[h].reserve < 1f ||
                    AnchorBusy(candidate.id)) continue;
                if (score < best)
                {
                    second = first; runnerUp = best;
                    first = i; best = score;
                }
                else { second = i; runnerUp = score; }
            }
            int added = 0;
            for (int n = 0; n < wantedCalm; n++)
            {
                int choice = n == 0 ? first : second;
                if (choice < 0) break;
                ref AarisLeafSourceIndex.Source source = ref candidates[choice];
                if (!Reserve(in source, Cause.Wind, now + n * .38d + Next(ref calmSeed) * .18d,
                    calmSeed, Vector3.zero, 0f, 0d, Vector3.zero, 0.25f, now)) break;
                added++;
                histories[History(source.treeId, now)].naturalAfter = now + 1.6d;
            }
            calmAt = now + (added == 0 ? .6d : 1.2d + Next(ref calmSeed) * .9d);
        }

        private int PickAnchor(int count, int treeId, ref uint seed)
        {
            int selected = -1, matches = 0;
            for (int i = 0; i < count; i++)
            {
                if (candidates[i].treeId != treeId) continue;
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
            double now = AarisFoliageReactions.Now;
            BeginFrame();
            if (!CameraReady(now) || blastCount >= AarisFoliageReactions.Capacity) return;
            Vector3 eye = view.transform.position;
            if ((eye - position).sqrMagnitude >
                    (VisibleDistance + radius) * (VisibleDistance + radius)) return;
            blastCount++;
            int found = sources.Query(position, radius, candidates);
            float total = 0f;
            for (int i = 0; i < found; i++)
            {
                ref readonly AarisLeafSourceIndex.Source source = ref candidates[i];
                // The spatial index is an XZ broad phase. Exposure must use
                // the same sphere as the actual shared tree-shock response.
                Vector3 delta = source.root - position;
                float proximity = Mathf.Clamp01(1f - delta.magnitude / radius);
                int h = History(source.treeId, now);
                weights[i] = proximity > 0f && histories[h].reserve >= 1f &&
                    InRange(in source, eye) && !AnchorBusy(source.id)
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
                away = away.sqrMagnitude > 0.0001f ? away.normalized : Vector3.forward;
                Vector3 side = new Vector3(-away.z, 0f, away.x);
                Vector3 direction = (away + side * ((Next(ref seed) - 0.5f) * 0.65f)).normalized;
                bool recoil = (i & 1) != 0; // reserve both stages before either can fill the pool
                double arrival = AarisFoliageReactions.TravelDelay(source.root, position);
                double delay = recoil ? 0.35d + Next(ref seed) * 0.65d : Next(ref seed) * 0.065d;
                Vector3 impulse = recoil ? Vector3.zero :
                    direction * ((2.5f + 6.5f * proximity) * (0.85f + Next(ref seed) * 0.3f)) +
                    Vector3.up * (0.5f + 1.7f * proximity);
                bool admitted = Reserve(in source, recoil ? Cause.Recoil : Cause.Blast,
                    now + arrival + delay, Hash((uint)source.id, seed, (uint)i),
                    position, radius, now + arrival + (recoil ? 1.2d : 0.25d), impulse, proximity, now);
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
            effect.playerShotFrame = Time.frameCount;
            return effect.ScheduleBullet(collider, hitPoint, direction.normalized);
        }

        private bool ScheduleBullet(Collider collider, Vector3 hitPoint, Vector3 direction)
        {
            double now = AarisFoliageReactions.Now;
            BeginFrame();
            if (now < bulletAfter || queryCount >= MaximumQueriesPerFrame || !CameraReady(now)) return false;
            Vector3 eye = view.transform.position;
            if ((eye - hitPoint).sqrMagnitude > VisibleDistance * VisibleDistance) return false;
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
                ref readonly AarisLeafSourceIndex.Source source = ref candidates[i];
                if (!InRange(in source, eye)) continue;
                Vector3 trunk = hitPoint - source.root;
                float trunkDistance = trunk.x * trunk.x + trunk.z * trunk.z;
                float trunkRadius = Mathf.Clamp(source.height * 0.045f, 0.3f, 1.1f);
                if (terrainTree && (trunkDistance > trunkRadius * trunkRadius ||
                    hitPoint.y > source.root.y + source.height * 0.92f)) continue;
                if (!terrainTree && trunkDistance > 16f) continue;
                float distance = (source.position - hitPoint).sqrMagnitude;
                // Only a nearer eligible hinge needs the shared slot scan.
                if (distance >= best || AnchorBusy(source.id)) continue;
                best = distance; nearest = i;
            }
            if (nearest < 0) return false;
            return ReserveBullet(nearest, count, hitPoint, direction, eye, best <= 9f, now);
        }

        // A physical trunk hit has its own path above. Baked canopy hinges can
        // also react to an unobstructed cosmetic ray through noncolliding leaf
        // cards. This query never participates in damage or impact selection.
        internal static bool BulletPath(Vector3 start, Vector3 end)
        {
            AarisFallingLeaves effect = Active;
            if (effect == null || !effect.CanAdmit || !AarisLeafMotion.Finite(start) ||
                !AarisLeafMotion.Finite(end)) return false;
            effect.playerShotFrame = Time.frameCount;
            return effect.ScheduleCanopyRay(start, end);
        }

        private bool ScheduleCanopyRay(Vector3 start, Vector3 end)
        {
            double now = AarisFoliageReactions.Now;
            BeginFrame();
            if (now < bulletAfter || now < bulletScanAfter || queryCount >= MaximumQueriesPerFrame ||
                !CameraReady(now)) return false;
            Vector3 eye = view.transform.position;
            if ((eye - start).sqrMagnitude > 36f) return false;
            Vector3 ray = end - start;
            float length = ray.magnitude;
            if (!AarisLeafMotion.Finite(length) || length < 1f) return false;
            Vector3 direction = ray / length;
            float span = Mathf.Min(length - 0.10f, VisibleDistance);
            bulletScanAfter = now + 0.10d;
            return QueryCanopyRay(start, direction, span, eye, now, Cause.Bullet);
        }

        // Rival gunfire already ends at its first confirmed hit. Queue at most one
        // nearby segment; player Update callbacks consume their original budget first.
        internal static void RivalBulletPath(Vector3 start, Vector3 end)
        {
            AarisFallingLeaves effect = Active;
            if (effect == null || !effect.CanAdmit || effect.view == null ||
                effect.rivalShotFrame == Time.frameCount || effect.playerShotFrame == Time.frameCount ||
                AarisFoliageReactions.Now < effect.rivalScanAfter) return;
            if (AarisLeafMotion.ClipRivalSegment(start, end, effect.view.transform.position,
                out effect.rivalStart, out effect.rivalDirection, out effect.rivalSpan))
                effect.rivalShotFrame = Time.frameCount;
        }

        private void LateUpdate()
        {
            if (rivalShotFrame != Time.frameCount || playerShotFrame == Time.frameCount ||
                !CanAdmit || view == null || !view.isActiveAndEnabled) return;
            BeginFrame();
            double now = AarisFoliageReactions.Now;
            rivalScanAfter = now + 0.35d;
            if (now < bulletAfter || queryCount >= MaximumQueriesPerFrame - 1) return;
            int free = 0;
            for (int i = 0; i < Capacity - CombatReserve; i++)
            {
                if (slots[i].state == State.Free) free++;
                else if (slots[i].cause == Cause.RivalBullet) return;
            }
            // One two-leaf response at a time and room for two subsequent player bursts.
            if (free >= 10) QueryCanopyRay(rivalStart, rivalDirection, rivalSpan,
                view.transform.position, now, Cause.RivalBullet);
        }

        // A query and all follow-up selections are synchronous. Read the
        // native camera transform once per shot, even in a dense 64-anchor cell.
        private bool QueryCanopyRay(Vector3 start, Vector3 direction, float span,
            Vector3 eye, double now, Cause cause)
        {
            float half = span * 0.5f;
            queryCount++;
            int found = sources.Query(start + direction * half, half + 1.65f, candidates);
            int nearest = -1;
            float distance = span;
            for (int i = 0; i < found; i++)
            {
                ref readonly AarisLeafSourceIndex.Source source = ref candidates[i];
                if (!InRange(in source, eye)) continue;
                Vector3 delta = source.position - start;
                float along = Vector3.Dot(delta, direction);
                if (along < 0.5f || along >= distance) continue;
                float radius = Mathf.Clamp(source.height * 0.049f, 0.7f, 1.65f);
                // Most nearby branches miss the ray. Reject those before
                // checking the leaf pool, and never shorten the ray for a busy hinge.
                if ((delta - direction * along).sqrMagnitude > radius * radius ||
                    AnchorBusy(source.id)) continue;
                nearest = i;
                distance = along;
            }
            return nearest >= 0 && ReserveBullet(nearest, found,
                start + direction * distance, direction, eye, true, now, cause);
        }

        private bool ReserveBullet(int first, int found, Vector3 hitPoint,
            Vector3 direction, Vector3 eye, bool canopy, double now, Cause cause = Cause.Bullet)
        {
            AarisLeafSourceIndex.Source selected = candidates[first];
            uint seed = Hash((uint)selected.id, ++sequence, 0x3c87ea57u);
            int wanted = canopy ? 2 + (int)(Next(ref seed) * 3f) : 1;
            if (cause == Cause.RivalBullet)
            {
                // Leave a full local burst in the tree's replenishing reserve.
                if (histories[History(selected.treeId, now)].reserve < 6f) return false;
                wanted = 2;
            }
            int admitted = 0;
            for (int i = 0; i < wanted; i++)
            {
                if (i > 0)
                {
                    int next = -1;
                    float nearestDistance = float.PositiveInfinity;
                    for (int j = 0; j < found; j++)
                    {
                        ref readonly AarisLeafSourceIndex.Source candidate = ref candidates[j];
                        if (candidate.treeId != selected.treeId || !InRange(in candidate, eye)) continue;
                        float distance = (candidate.position - hitPoint).sqrMagnitude;
                        if (distance < nearestDistance && distance <= 25f && !AnchorBusy(candidate.id))
                        { nearestDistance = distance; next = j; }
                    }
                    if (next < 0) break;
                    selected = candidates[next];
                }
                Vector3 impulse = canopy ?
                    direction * (1.7f + Next(ref seed) * 1.3f) + Vector3.up * 0.45f : Vector3.zero;
                if (Reserve(in selected, cause, now + 0.03d + Next(ref seed) * 0.12d,
                    seed, Vector3.zero, 0f, 0d, impulse, canopy ? 0.6f : 0.25f, now)) admitted++;
            }
            if (admitted > 0 && cause == Cause.Bullet) bulletAfter = now + 0.18d;
            return admitted > 0;
        }

        internal static bool HasTreeAncestry(Collider collider)
        {
            if (collider.GetComponentInParent<Tree>() != null) return true;
            LODGroup lod = collider.GetComponentInParent<LODGroup>();
            if (lod == null) return false;
            Renderer renderer = lod.GetComponentInChildren<Renderer>();
            Material candidate = renderer != null ? renderer.sharedMaterial : null;
            return candidate != null && candidate.shader != null &&
                candidate.shader == AarisShaderCache.Find("Aaris/Nature/SpeedTree8Mobile");
        }

        private bool Reserve(in AarisLeafSourceIndex.Source source, Cause cause, double due,
            uint seed, Vector3 blast, float radius, double deadline, Vector3 impulse,
            float intensity, double now)
        {
            if (AnchorBusy(source.id)) return false;
            int history = History(source.treeId, now);
            if (histories[history].reserve < 1f) return false;
            int index = Acquire(cause);
            if (index < 0) return false;
            histories[history].reserve -= 1f;
            slots[index] = new Slot
            {
                state = State.Reserved, cause = cause, anchorId = source.id, treeId = source.treeId,
                seed = seed, due = due, blast = blast, radius = radius,
                position = source.position, behindViewSince = -1d,
                deadline = deadline > 0d ? deadline : due + (cause == Cause.Wind ? 2.5d : 0.45d),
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

        private int Acquire(Cause cause)
        {
            int last = cause == Cause.Blast || cause == Cause.Recoil ? Capacity : Capacity - CombatReserve;
            for (int i = 0; i < last; i++)
                if (slots[i].state == State.Free) return i;
            return -1;
        }

        private bool Release(int index, double now)
        {
            exhaustedPhysicsBudget = false;
            ref Slot slot = ref slots[index];
            if (!sources.TryGet(slot.anchorId, out AarisLeafSourceIndex.Source source) ||
                source.treeId != slot.treeId || !Relevant(in source)) return false;
            AarisFoliageReactions.CurrentMotion(source.position, source.root, source.height,
                out Vector3 origin, out Vector3 branchVelocity);
            uint seed = slot.seed;
            AarisLandscapeWind wind = AarisLandscapeWind.Active;
            if (slot.cause == Cause.Wind && (wind == null || !wind.IsBlowing)) return false;
            Vector3 terminal = new Vector3(0f, -(1.1f + Next(ref seed) * 0.45f), 0f);
            Vector3 initial = branchVelocity + slot.impulse;
            if (wind != null)
            {
                // The bake retains the native tree root/height. Match its
                // common sway axis without depending on a leaf-facing card.
                origin += wind.CanopyDisplacement(source.position, source.root, source.height);
                if (slot.cause == Cause.Wind)
                    initial += wind.Direction * (0.12f + wind.Sample(source.root) * 0.22f);
            }
            if (slot.radius > 0f && !Exposed(slot.blast, origin)) return false;
            initial += new Vector3((Next(ref seed) - 0.5f) * 0.16f, -0.03f,
                (Next(ref seed) - 0.5f) * 0.16f);
            slot.flight = AarisLeafMotion.Create(origin, initial, terminal, source.normal, source.uvRect, seed,
                size: slot.cause == Cause.Wind ? AarisLeafMotion.WindLeafSize : .14f,
                releaseDirection: wind != null && wind.IsBlowing ? wind.Direction : initial);
            if (!AarisLeafMotion.Valid(in slot.flight) || !Ground(origin, out float ground, out _, out _) ||
                origin.y <= ground + 0.35f) return false;
            slot.position = origin;
            if (!PlanLiveSegment(index, ref slot)) return false;
            slot.state = State.Airborne;
            AarisAudioDirector.FoliageRelease(origin, slot.cause == Cause.Wind
                ? .10f + slot.intensity * .2f : 0.2f + slot.intensity * 0.3f);
            return true;
        }

        private static Vector3 FuturePosition(in Slot slot, Vector3 flow, float step)
        {
            AarisLeafMotion.Carry carry = slot.carry;
            AarisLeafMotion.Advect(ref carry, flow, slot.flight.drag, step);
            return AarisLeafMotion.EvaluateUnconstrained(in slot.flight, slot.age + step) + carry.offset;
        }

        private bool PlanLiveSegment(int index, ref Slot slot, Vector3? testFlow = null)
        {
            exhaustedPhysicsBudget = false;
            if (slot.age + FlightLookahead > AarisLeafMotion.MaximumFlightTime) return false;
            AarisLandscapeWind wind = AarisLandscapeWind.Active;
            Vector3 flow = testFlow ?? (wind != null ? wind.CarryVelocity(slot.position) : Vector3.zero);
            float step = FlightLookahead;
            Vector3 goal = FuturePosition(in slot, flow, step);
            if ((goal - slot.flight.origin).sqrMagnitude > 56f * 56f ||
                !Ground(goal, out float height, out Vector3 normal, out _)) return false;
            bool landing = goal.y <= height + ContactClearance;
            float settleDrop = 0f;
            if (landing)
            {
                // Converging airborne paths bypass the release limit. The
                // nine bisections, final contact and eight footprint samples
                // are native terrain work, invisible to the physics counter.
                // Match release throughput and reuse the existing fair retry
                // at the last certified point, including on a rejected patch.
                // A second landing can cost another 18 terrain samples. On
                // a busy mobile frame leave it at its last certified position
                // and give it first access on the next update.
                if (landingPlansThisFrame >= MaximumPlansPerFrame ||
                    (landingPlansThisFrame > 0 && AarisMobileStreamingFrameGate.PaceOptionalWork &&
                        (AarisMobileStreamingFrameGate.CameraTurning || AarisMobileStreamingFrameGate.LateFrameBusy)))
                {
                    exhaustedPhysicsBudget = true;
                    return false;
                }
                landingPlansThisFrame++;
                float low = 0f, high = step;
                for (int n = 0; n < 9; n++)
                {
                    float middle = (low + high) * 0.5f;
                    Vector3 part = FuturePosition(in slot, flow, middle);
                    if (!Ground(part, out float y, out _, out _)) return false;
                    if (part.y > y + ContactClearance) low = middle;
                    else high = middle;
                }
                step = (low + high) * 0.5f;
                goal = FuturePosition(in slot, flow, step);
                if (!Ground(goal, out height, out normal, out _) ||
                    Mathf.Abs(goal.y - height - ContactClearance) > 0.004f ||
                    !PlanarPatch(goal, normal, AarisLeafMotion.CardRadius(in slot.flight), goal.y - height, out settleDrop)) return false;
            }

            float airAcceleration = (slot.carry.velocity - flow).magnitude * slot.flight.drag;
            if (!ClearSegment(in slot.flight, slot.position, goal, slot.age, slot.age + step, airAcceleration))
                return false;
            slot.checkedUntil = slot.age + step;
            slot.flow = flow;
            if (landing)
            {
                slot.flight.touchesGround = true;
                slot.flight.contactTime = slot.checkedUntil;
                slot.flight.contactPosition = goal;
                slot.flight.contactNormal = normal;
                slot.flight.settleDrop = settleDrop;
                slot.flight.lifetime = slot.checkedUntil + 2.30f + (slot.flight.seed * 1.30f);
            }
            // Upload style only at admission or when a real contact is found.
            return slot.state != State.Reserved && !landing || gpu.Set(index, in slot.flight, slot.age);
        }

        private void StepLeaf(int index, float dt)
        {
            if (dt <= 0f) return;
            ref Slot slot = ref slots[index];
            float nextAge = slot.age + dt;
            if (slot.state == State.Airborne && !slot.flight.touchesGround && nextAge > slot.checkedUntil &&
                !PlanLiveSegment(index, ref slot))
            {
                if (exhaustedPhysicsBudget)
                    nextAge = Mathf.Min(nextAge, slot.checkedUntil);
                else
                {
                    // Unsupported ground or an obstruction consumes the short
                    // fade at the last certified point. Never snap through it.
                    slot.flight.contactTime = Mathf.Max(0.0001f, slot.age);
                    slot.flight.contactPosition = slot.position;
                    slot.flight.lifetime = slot.age + 0.55f;
                    slot.state = State.Resting;
                    gpu.Set(index, in slot.flight, slot.age);
                }
            }

            if (nextAge >= slot.flight.lifetime) { Free(index, false); return; }
            if (nextAge >= slot.flight.contactTime && slot.flight.touchesGround)
            {
                slot.position = slot.flight.contactPosition;
                slot.state = State.Resting;
            }
            else if (slot.state == State.Airborne)
            {
                MoveToAge(ref slot, nextAge);
            }
            slot.age = nextAge;
            gpu.SetCarry(index, slot.carry.offset, nextAge);
        }

        private static void MoveToAge(ref Slot slot, float age)
        {
            AarisLeafMotion.Advect(ref slot.carry, slot.flow, slot.flight.drag, age - slot.age);
            slot.position = AarisLeafMotion.EvaluateUnconstrained(in slot.flight, age) + slot.carry.offset;
            slot.age = age;
        }

        private bool Ground(Vector3 point, out float height, out Vector3 normal, out TerrainCollider collider)
        {
            height = 0f; normal = Vector3.up; collider = null;
            if (!AarisLeafMotion.Finite(point)) return false;
            for (int i = 0; i < groundCount; i++)
            {
                ref readonly GroundTile tile = ref groundTiles[i];
                float u = (point.x - tile.origin.x) / tile.size.x;
                float v = (point.z - tile.origin.z) / tile.size.z;
                if (u < 0f || u > 1f || v < 0f || v > 1f) continue;
                // Reject other tiles before crossing into Unity for component
                // state. Keep the original order and inclusive tile seams.
                if (tile.terrain == null || !tile.terrain.isActiveAndEnabled || tile.data == null ||
                    tile.collider == null || !tile.collider.enabled) continue;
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

#if UNITY_EDITOR
        // The native fixture drives the same certified segments that ship to
        // players. Test path and per-frame workload without a physics clock.
        private bool PlanContact(ref AarisLeafMotion.Flight flight)
        {
            if (!Ground(flight.origin, out float ground, out _, out _) ||
                flight.origin.y <= ground + 0.35f) return false;
            var slot = new Slot { state = State.Airborne, position = flight.origin, flight = flight };
            int peak = 0;
            while (slot.age + FlightLookahead <= AarisLeafMotion.MaximumFlightTime)
            {
                physicsQueriesThisFrame = landingPlansThisFrame = 0;
                bool clear = PlanLiveSegment(0, ref slot, Vector3.zero);
                peak = Mathf.Max(peak, physicsQueriesThisFrame);
                if (!clear) break;
                if (slot.flight.touchesGround)
                {
                    flight = slot.flight;
                    physicsQueriesThisFrame = peak;
                    return true;
                }
                MoveToAge(ref slot, slot.checkedUntil);
            }
            physicsQueriesThisFrame = peak;
            return false;
        }
#endif

        private bool PlanarPatch(Vector3 contact, Vector3 normal, float radius,
            float centerClearance, out float settleDrop)
        {
            const float surfaceBias = 0.003f;
            settleDrop = Mathf.Max(0f, centerClearance - surfaceBias);
            // The shader's final settling plane is permitted only on a small,
            // smooth native terrain patch. Unsupported ledges/roofs are skipped.
            for (int i = 0; i < 8; i++)
            {
                float angle = i * (Mathf.PI * 0.25f);
                Vector3 q = contact + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                if (!Ground(q, out float y, out Vector3 n, out _)) return false;
                float planeY = contact.y - (normal.x * (q.x - contact.x) +
                    normal.z * (q.z - contact.z)) / normal.y;
                settleDrop = Mathf.Min(settleDrop, planeY - y - surfaceBias);
                if (y > planeY - 0.008f || planeY - y > 0.055f || Vector3.Dot(n, normal) < 0.97f)
                    return false;
            }
            return true;
        }

        private bool ClearSegment(in AarisLeafMotion.Flight flight, Vector3 start, Vector3 end,
            float startTime, float endTime, float airAcceleration = 0f)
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
            float pad = dt * dt * 0.125f;
            float flutter = Mathf.Min(2f * AarisLeafMotion.MaxHorizontalDeviation(in flight), 40f * pad);
            float radius = AarisLeafMotion.CardRadius(in flight) + flutter +
                (accelerationBound + airAcceleration) * pad;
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
        }

        private void ClearPool()
        {
            for (int i = 0; i < Capacity; i++) Free(i, true);
            Array.Clear(histories, 0, histories.Length);
            view = null;
            cameraSearchAt = 0d;
            cameraSearchFrame = -1;
            firstFlightSlot = 0;
            rivalShotFrame = playerShotFrame = -1;
            rivalScanAfter = 0d;
            lastStepAt = AarisFoliageReactions.Now;
            if (material != null) DrawLeaves();
            ScheduleWeather(lastStepAt);
        }

        private void OnApplicationPause(bool paused)
        {
            suspended = paused;
            lastStepAt = AarisFoliageReactions.Now;
        }

        private void OnDisable()
        {
            if (loading != null) { StopCoroutine(loading); loading = null; }
            ClearPool();
        }

        private void OnDestroy()
        {
            if (Active == this) Active = null;
            if (leafBatch != null) Destroy(leafBatch.gameObject);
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
