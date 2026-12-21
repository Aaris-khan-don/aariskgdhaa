using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
using Unity.Profiling;
#endif

namespace Aaris.MapReview
{
    /// <summary>A match-local, two-event supply drop with reused render objects.</summary>
    [DisallowMultipleComponent]
    public sealed class AarisTacticalAirdrop : MonoBehaviour
    {
        public enum AirdropPhase { Waiting, Flyover, Descending, Landed, Exhausted }
        public const float FlightSeconds = 8f;
        public const float DescentSeconds = 22f;
        internal const float ReleaseHeight = 145f;
        private const int MaximumDrops = 2;
        private const int SiteAttemptLimit = 16;
#if UNITY_ANDROID && !UNITY_EDITOR
        private const int SitesPerUpdate = 1;
#else
        private const int SitesPerUpdate = SiteAttemptLimit;
#endif
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static readonly ProfilerMarker k_AirdropTick =
            new ProfilerMarker("Aaris.Airdrop.Tick");
#endif
        private AarisOfflineBRDirector director;
        private AarisDeathCrateWorld loot;
        private Transform player;
        private GameObject plane, crate, canopy, smoke;
        private Mesh canopyMesh, cordMesh, smokeMesh;
        private Material canopyPaint, cordPaint, smokePaint;
        private readonly int[] supplyIds = new int[MaximumDrops];
        private AarisWeaponSpec sniper, rifle;
        private Vector3 flightDirection, flightStart;
        private float phaseStarted, flyoverStarted, nextScheduleAt, nextLootPollAt;
        private float nextDropElapsed = 105f, resetEpoch;
        private int supplyId, rejectedSites;
        private bool prepared, prewarming;
        private float nextFlybyAudioAt;
        private Coroutine prewarm;

        public AirdropPhase Phase { get; private set; }
        public Vector3 LandingPosition { get; private set; }
        public Vector3 CratePosition => crate != null ? crate.transform.position : LandingPosition;
        public int DropRevision { get; private set; }
        public bool Prepared => prepared;
        public bool HasLoot => Phase == AirdropPhase.Landed && supplyId != 0;
        public bool HasMarker => Phase == AirdropPhase.Flyover ||
            Phase == AirdropPhase.Descending || HasLoot;
        public bool AttractsRivals => Phase == AirdropPhase.Descending || HasLoot;

        internal void Bind(AarisOfflineBRDirector owner, AarisDeathCrateWorld world, Transform target)
        {
            director = owner;
            loot = world;
            player = target;
            if (!prepared && !prewarming)
            {
                prewarming = true;
                prewarm = StartCoroutine(PrepareVisuals());
            }
        }

        private IEnumerator PrepareVisuals()
        {
            // Essential landing/first gun work gets the first twelve seconds.
            while (director != null && (!director.CanEngage || director.MatchElapsed < 12f))
                yield return null;
            const AarisMobileStreamingFrameGate.Work work = AarisMobileStreamingFrameGate.Work.GroundSupply;
            ResourceRequest request;
            while ((request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<GameObject>(
                "AarisDrop/CargoPlane", work, due: true)) == null) yield return null;
            yield return request;
            while (!AarisSupplyGeometry.PrepareCrate()) yield return null;
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true)) yield return null;
            // Measure integration only. Waiting for a ResourceRequest or the
            // next admission is not time spent on the main thread.
            using (new AarisMobileStreamingFrameGate.WorkTimer(work))
            {
                plane = AarisOfflineDropVisuals.CreatePlane(Vector3.zero, Quaternion.identity,
                    out _, request.asset as GameObject, false, true);
                plane.name = "Aaris Supply Aircraft (reused)";
                plane.transform.SetParent(transform, true);
                plane.SetActive(false);
            }
            yield return null;
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true)) yield return null;
            using (new AarisMobileStreamingFrameGate.WorkTimer(work))
            {
                crate = new GameObject("Aaris Supply Crate", typeof(MeshFilter), typeof(MeshRenderer));
                crate.transform.SetParent(transform, false);
                crate.GetComponent<MeshFilter>().sharedMesh = AarisSupplyGeometry.Crate;
                MeshRenderer crateRenderer = crate.GetComponent<MeshRenderer>();
                crateRenderer.sharedMaterial = AarisSupplyGeometry.Finish;
                crateRenderer.shadowCastingMode = ShadowCastingMode.Off;
                crate.transform.localScale = Vector3.one * 2.2f;
                crate.SetActive(false);
            }
            yield return null;
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true)) yield return null;
            using (new AarisMobileStreamingFrameGate.WorkTimer(work))
                BuildCanopy();
            yield return null;
            while ((request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Shader>(
                "AarisAirdropSmoke", work, due: true)) == null) yield return null;
            yield return request;
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work, due: true)) yield return null;
            using (new AarisMobileStreamingFrameGate.WorkTimer(work))
            {
                BuildSmoke(request.asset as Shader);
                sniper = AarisWeaponCatalog.Get("Sniper");
                rifle = AarisWeaponCatalog.Get("BattleRifle");
            }
            prepared = plane != null && crate != null && canopy != null && smoke != null &&
                sniper != null && rifle != null;
            prewarming = false;
            prewarm = null;
        }

        private static MeshRenderer RenderMesh(GameObject root, Mesh mesh, Material material)
        {
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            return renderer;
        }

        private void BuildCanopy()
        {
            // A small taut cargo parachute: one 48-triangle canopy plus four
            // narrow suspension ribbons; no cloth solver or particle system.
            const int segments = 12;
            Vector3[] points = new Vector3[(segments + 1) * 3];
            Vector2[] uv = new Vector2[points.Length];
            int[] triangles = new int[segments * 2 * 6];
            int ti = 0;
            for (int ring = 0; ring < 3; ring++)
                for (int i = 0; i <= segments; i++)
                {
                    float angle = i * Mathf.PI * 2f / segments;
                    float radius = ring == 0 ? .2f : ring == 1 ? 2.4f : 3.9f;
                    float y = ring == 0 ? 8.3f : ring == 1 ? 7.8f : 6.3f;
                    int index = ring * (segments + 1) + i;
                    points[index] = new Vector3(Mathf.Cos(angle) * radius, y,
                        Mathf.Sin(angle) * radius);
                    uv[index] = new Vector2(i / (float)segments, ring * .5f);
                    if (ring == 0 || i == segments) continue;
                    int a = (ring - 1) * (segments + 1) + i;
                    int b = ring * (segments + 1) + i;
                    triangles[ti++] = a; triangles[ti++] = b; triangles[ti++] = a + 1;
                    triangles[ti++] = a + 1; triangles[ti++] = b; triangles[ti++] = b + 1;
                }
            canopyMesh = new Mesh { name = "Aaris Cargo Parachute 48 triangles" };
            canopyMesh.vertices = points; canopyMesh.uv = uv; canopyMesh.triangles = triangles;
            canopyMesh.RecalculateNormals(); canopyMesh.RecalculateBounds();
            canopyMesh.UploadMeshData(true);
            Shader lit = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            canopyPaint = new Material(lit) { name = "Aaris Supply Canopy Ivory" };
            canopyPaint.SetColor("_BaseColor", new Color(.92f, .86f, .66f, 1f));
            canopyPaint.SetFloat("_Cull", 0f);
            canopyPaint.SetFloat("_Smoothness", .12f);
            canopy = new GameObject("Aaris Supply Parachute");
            canopy.transform.SetParent(transform, false);
            RenderMesh(canopy, canopyMesh, canopyPaint);
            Vector3[] ropes = new Vector3[16];
            int[] ropeTriangles = new int[24];
            for (int i = 0; i < 4; i++)
            {
                float a = i * Mathf.PI * .5f + Mathf.PI * .25f;
                Vector3 lower = new Vector3(Mathf.Cos(a) * .65f, .6f, Mathf.Sin(a) * .65f);
                Vector3 upper = new Vector3(Mathf.Cos(a) * 3.9f, 6.3f, Mathf.Sin(a) * 3.9f);
                Vector3 side = new Vector3(-Mathf.Sin(a), 0f, Mathf.Cos(a)) * .028f;
                int v = i * 4, t = i * 6;
                ropes[v] = lower - side; ropes[v + 1] = lower + side;
                ropes[v + 2] = upper - side; ropes[v + 3] = upper + side;
                ropeTriangles[t] = v; ropeTriangles[t + 1] = v + 2; ropeTriangles[t + 2] = v + 1;
                ropeTriangles[t + 3] = v + 1; ropeTriangles[t + 4] = v + 2; ropeTriangles[t + 5] = v + 3;
            }
            cordMesh = new Mesh { name = "Aaris Cargo Suspension 8 triangles" };
            cordMesh.vertices = ropes; cordMesh.triangles = ropeTriangles;
            cordMesh.RecalculateNormals(); cordMesh.RecalculateBounds(); cordMesh.UploadMeshData(true);
            cordPaint = new Material(canopyPaint) { name = "Aaris Supply Suspension" };
            cordPaint.SetColor("_BaseColor", new Color(.16f, .18f, .17f, 1f));
            GameObject cords = new GameObject("Supply suspension");
            cords.transform.SetParent(canopy.transform, false);
            RenderMesh(cords, cordMesh, cordPaint);
            canopy.SetActive(false);
        }

        private void BuildSmoke(Shader shader)
        {
            if (shader == null) return;
            const int strips = 6;
            Vector3[] vertices = new Vector3[(strips + 1) * 2];
            Vector2[] uv = new Vector2[vertices.Length];
            int[] triangles = new int[strips * 6];
            for (int i = 0; i <= strips; i++)
            {
                float t = i / (float)strips;
                float width = Mathf.Lerp(.45f, 1.65f, t);
                vertices[i * 2] = new Vector3(-width, t * 22f, 0f);
                vertices[i * 2 + 1] = new Vector3(width, t * 22f, 0f);
                uv[i * 2] = new Vector2(0f, t); uv[i * 2 + 1] = new Vector2(1f, t);
                if (i == strips) continue;
                int o = i * 6, v = i * 2;
                triangles[o] = v; triangles[o + 1] = v + 2; triangles[o + 2] = v + 1;
                triangles[o + 3] = v + 1; triangles[o + 4] = v + 2; triangles[o + 5] = v + 3;
            }
            smokeMesh = new Mesh { name = "Aaris Supply Smoke 12 triangles" };
            smokeMesh.vertices = vertices; smokeMesh.uv = uv; smokeMesh.triangles = triangles;
            // Shader billboard and lateral wind stay inside this authored bound.
            smokeMesh.bounds = new Bounds(Vector3.up * 11f, new Vector3(12f, 24f, 12f));
            smokeMesh.UploadMeshData(true);
            smokePaint = new Material(shader) { name = "Aaris Single Ribbon Red Smoke" };
            smoke = new GameObject("Aaris Single Supply Smoke Ribbon");
            smoke.transform.SetParent(transform, false);
            RenderMesh(smoke, smokeMesh, smokePaint);
            smoke.SetActive(false);
        }

        private void Update()
        {
            // Only flight needs every frame. Keep the two clocks independent:
            // a landed first crate can still be replaced by the second flight.
            float now = Time.time;
            bool scheduleDue = DropRevision < MaximumDrops && now >= nextScheduleAt;
            bool tickDue = Phase == AirdropPhase.Flyover || Phase == AirdropPhase.Descending ||
                (Phase == AirdropPhase.Landed && now >= nextLootPollAt);
            if (!scheduleDue && !tickDue) return;
            if (director == null || !director.CanEngage) return;
            if (scheduleDue)
            {
                nextScheduleAt = now + .75f;
                // A successful launch must animate on this same frame.
                if (TryScheduleDrop(director.MatchElapsed)) tickDue = true;
            }
            if (tickDue) TickAirdrop(now);
        }

        public bool TryScheduleDrop(float elapsed)
        {
            if (!prepared || director == null || !director.CanEngage ||
                DropRevision >= MaximumDrops || elapsed < nextDropElapsed ||
                Phase == AirdropPhase.Flyover || Phase == AirdropPhase.Descending) return false;
            // Android checks a single descent corridor per rendered Update.
            // Resume on the following frame without waiting for the .75s poll.
            if (!director.TryChooseAirdropSite(SitesPerUpdate, out Vector3 location))
            {
                rejectedSites += SitesPerUpdate;
                if (rejectedSites < SiteAttemptLimit)
                {
                    nextScheduleAt = Time.time;
                    return false;
                }
                rejectedSites = 0;
                nextDropElapsed = elapsed + 6f;
                return false;
            }
            rejectedSites = 0;
            // Older unclaimed contents remain in the ordinary streamed loot
            // store while the same aircraft/crate rendering pool is reused.
            if (supplyId != 0) loot.ReleaseSupplyVisual(supplyId);
            supplyId = 0;
            smoke.SetActive(false);
            canopy.SetActive(false);
            crate.SetActive(false);
            LandingPosition = location;
            DropRevision++;
            nextDropElapsed = DropRevision == 1 ? Mathf.Max(resetEpoch + 255f, elapsed + 90f) : float.PositiveInfinity;
            float angle = DropRevision == 1 ? .72f : 2.05f;
            flightDirection = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
            flightStart = location + Vector3.up * ReleaseHeight - flightDirection * 520f;
            plane.transform.SetPositionAndRotation(flightStart, Quaternion.LookRotation(flightDirection));
            plane.SetActive(true);
            phaseStarted = flyoverStarted = Time.time;
            nextFlybyAudioAt = 0f;
            Phase = AirdropPhase.Flyover;
            AarisTacticalAwareness.PublishAirdrop(location, true);
            return true;
        }

        public void TickAirdrop(float now)
        {
            if (!prepared || director == null || !director.CanEngage ||
                Phase == AirdropPhase.Waiting || Phase == AirdropPhase.Exhausted) return;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            using var scope = k_AirdropTick.Auto();
#endif
            if (plane.activeSelf)
            {
                float flight = Mathf.Max(0f, now - flyoverStarted);
                plane.transform.position = flightStart + flightDirection * (flight * 65f);
                if (flight >= 1f && now >= nextFlybyAudioAt)
                {
                    nextFlybyAudioAt = now + .25f;
                    AarisAudioDirector.AirdropFlyover(plane.transform.position);
                }
                if (flight >= FlightSeconds * 2f + 2f)
                {
                    plane.SetActive(false);
                    AarisAudioDirector.StopAirdropFlyover();
                }
            }
            if (Phase == AirdropPhase.Flyover && now - phaseStarted >= FlightSeconds)
            {
                phaseStarted += FlightSeconds;
                Phase = AirdropPhase.Descending;
                crate.SetActive(true);
                canopy.SetActive(true);
            }
            if (Phase == AirdropPhase.Descending)
            {
                float t = Mathf.Clamp01((now - phaseStarted) / DescentSeconds);
                // Lateral pendulum fades into a precise, validated ground site.
                float sway = (1f - t) * Mathf.Sin(t * Mathf.PI * 5f) * 3.2f;
                Vector3 position = LandingPosition + Vector3.up * (ReleaseHeight * (1f - t)) +
                    Vector3.Cross(flightDirection, Vector3.up) * sway;
                crate.transform.SetPositionAndRotation(position,
                    Quaternion.Euler(0f, 18f + t * 25f, sway * .55f));
                canopy.transform.SetPositionAndRotation(position,
                    Quaternion.Euler(sway * .9f, 18f + t * 25f, -sway));
                if (t >= 1f) Land(now);
            }
            else if (Phase == AirdropPhase.Landed && now >= nextLootPollAt)
            {
                nextLootPollAt = now + .5f;
                if (!loot.HasSupply(supplyId))
                {
                    supplyId = 0;
                    Phase = AirdropPhase.Exhausted;
                    smoke.SetActive(false);
                    // An emptied crate remains a quiet world prop until reuse.
                    AarisTacticalAwareness.PublishAirdrop(LandingPosition, false);
                }
            }
        }

        private void Land(float now)
        {
            crate.transform.SetPositionAndRotation(LandingPosition, Quaternion.Euler(0f, 43f, 0f));
            canopy.SetActive(false);
            smoke.transform.position = LandingPosition;
            smoke.SetActive(true);
            AarisWeaponSpec gun = DropRevision % 2 == 1 ? sniper : rifle;
            supplyId = loot.SpawnSupply(LandingPosition, gun, (uint)(0xA17D0000 + DropRevision));
            supplyIds[DropRevision - 1] = supplyId;
            Phase = AirdropPhase.Landed;
            phaseStarted = now;
            nextLootPollAt = now + .5f;
        }

        internal bool TryTakeForRival(Transform rival, out AarisWeaponState weapon,
            out int medkits, out bool helmet, out bool vest)
        {
            weapon = null; medkits = 0; helmet = vest = false;
            return HasLoot && loot.TryTakeSupplyForRival(supplyId, rival,
                out weapon, out medkits, out helmet, out vest);
        }

        public void ResetForNewMatch()
        {
            if (loot != null)
                for (int i = 0; i < supplyIds.Length; i++)
                    if (supplyIds[i] != 0) loot.RemoveSupply(supplyIds[i]);
            for (int i = 0; i < supplyIds.Length; i++) supplyIds[i] = 0;
            Phase = AirdropPhase.Waiting;
            DropRevision = supplyId = rejectedSites = 0;
            LandingPosition = Vector3.zero;
            resetEpoch = director != null ? director.MatchElapsed : 0f;
            nextDropElapsed = resetEpoch + 105f;
            phaseStarted = flyoverStarted = nextScheduleAt = nextLootPollAt = 0f;
            nextScheduleAt = Time.time + .32f;
            nextFlybyAudioAt = 0f;
            AarisAudioDirector.StopAirdropFlyover();
            if (plane != null) plane.SetActive(false);
            if (crate != null) crate.SetActive(false);
            if (canopy != null) canopy.SetActive(false);
            if (smoke != null) smoke.SetActive(false);
            AarisTacticalAwareness.PublishAirdrop(Vector3.zero, false);
        }

        private void OnDestroy()
        {
            ResetForNewMatch();
            if (prewarm != null) StopCoroutine(prewarm);
            if (canopyMesh != null) Destroy(canopyMesh);
            if (cordMesh != null) Destroy(cordMesh);
            if (smokeMesh != null) Destroy(smokeMesh);
            if (canopyPaint != null) Destroy(canopyPaint);
            if (cordPaint != null) Destroy(cordPaint);
            if (smokePaint != null) Destroy(smokePaint);
        }
    }
}
