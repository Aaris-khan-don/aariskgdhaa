using UnityEngine;
using UnityEngine.Rendering;
using Unity.Profiling;

namespace Aaris.MapReview
{
    /// <summary>First-contact prediction of the same grenade launch, gravity and damping; no bounce promise.</summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(280)]
    public sealed class AarisGrenadeTrajectory : MonoBehaviour
    {
        public const int SampleCount = 24;
        private static readonly ProfilerMarker PreviewMarker = new ProfilerMarker("Aaris.GrenadePreview");
        private readonly Vector3[] points = new Vector3[SampleCount];
        private readonly RaycastHit[] hits = new RaycastHit[48];
        private readonly Collider[] overlaps = new Collider[32];
        private AarisOfflineTacticalHUD owner;
        private LineRenderer arc;
        private GameObject impact;
        private Mesh impactMesh;
        private Material material;
        private float nextRefresh;
        public bool Visible => arc != null && arc.enabled;
        public bool HasImpact { get; private set; }
        public Vector3 PredictedImpact { get; private set; }
        public int VisiblePointCount { get; private set; }

        private void Awake()
        {
            owner = GetComponent<AarisOfflineTacticalHUD>();
            var line = new GameObject("Grenade trajectory - first contact");
            line.transform.SetParent(transform, false);
            arc = line.AddComponent<LineRenderer>();
            arc.enabled = false;
            arc.useWorldSpace = true;
            arc.positionCount = SampleCount;
            arc.startWidth = .035f;
            arc.endWidth = .065f;
            arc.numCapVertices = 0;
            arc.numCornerVertices = 0;
            arc.shadowCastingMode = ShadowCastingMode.Off;
            arc.receiveShadows = false;
            arc.lightProbeUsage = LightProbeUsage.Off;
            arc.reflectionProbeUsage = ReflectionProbeUsage.Off;
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Unlit");
            if (shader == null) { enabled = false; return; }
            material = new Material(shader) { name = "Aaris trajectory shared finish" };
            material.SetColor("_BaseColor", new Color(.25f, 1f, .55f, 1f));
            arc.sharedMaterial = material;
            impact = new GameObject("Grenade first contact marker", typeof(MeshFilter), typeof(MeshRenderer));
            impact.transform.SetParent(transform, false);
            var vertices = new Vector3[13];
            var triangles = new int[36];
            for (int i = 0; i < 12; i++)
            {
                float angle = i * Mathf.PI / 6f;
                vertices[i + 1] = new Vector3(Mathf.Sin(angle) * .18f, 0f, Mathf.Cos(angle) * .18f);
                triangles[i * 3] = 0; triangles[i * 3 + 1] = i + 1;
                triangles[i * 3 + 2] = (i + 1) % 12 + 1;
            }
            impactMesh = new Mesh { name = "Aaris grenade contact disc" };
            impactMesh.vertices = vertices; impactMesh.triangles = triangles;
            impactMesh.RecalculateNormals(); impactMesh.RecalculateBounds();
            impact.GetComponent<MeshFilter>().sharedMesh = impactMesh;
            MeshRenderer renderer = impact.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            impact.SetActive(false);
        }

        private void LateUpdate()
        {
            if (owner == null || !owner.GrenadeAiming || Time.timeScale <= 0f)
            { ResetForNewMatch(); return; }
            if (Time.unscaledTime < nextRefresh) return;
            RefreshPreview();
        }

        public void RefreshPreview()
        {
            nextRefresh = Time.unscaledTime + 1f / 12f;
            if (owner == null || arc == null || material == null || !owner.GrenadeAiming ||
                !owner.TryGetGrenadePreview(out Vector3 hand, out Vector3 start, out Vector3 velocity))
            { HidePreview(); return; }
            using (PreviewMarker.Auto())
            {
                if (BlockedRelease(hand, start)) { HidePreview(); return; }
                HasImpact = false;
                Vector3 position = start;
                Vector3 normal = Vector3.up;
                points[0] = start;
                int used = 1;
                float segmentTime = AarisOfflineFragGrenade.DefaultFuseSeconds / (SampleCount - 1);
                float fixedStep = Mathf.Clamp(Time.fixedDeltaTime, .005f, .04f);
                Vector3 previousStep = start, latestStep = start;
                float simulatedTime = 0f;
                Vector3 gravity = Physics.gravity;
                float damping = Mathf.Max(0f, 1f - AarisOfflineFragGrenade.LaunchDamping * fixedStep);
                float castRadius = AarisOfflineFragGrenade.PhysicalRadius +
                    gravity.magnitude * segmentTime * segmentTime * .125f;
                for (int i = 1; i < SampleCount; i++)
                {
                    // Keep one physics clock across the 24 display samples.
                    // A short last step per segment rewinds damping relative
                    // to the released Rigidbody and shifts the landing cue.
                    float sampleTime = i * segmentTime;
                    while (simulatedTime < sampleTime)
                    {
                        previousStep = latestStep;
                        velocity = (velocity + gravity * fixedStep) * damping;
                        latestStep += velocity * fixedStep;
                        simulatedTime += fixedStep;
                    }
                    Vector3 next = Vector3.Lerp(previousStep, latestStep,
                        (sampleTime - (simulatedTime - fixedStep)) / fixedStep);
                    Vector3 delta = next - position;
                    float distance = delta.magnitude;
                    int count = distance > .0001f ? Physics.SphereCastNonAlloc(position,
                        castRadius,
                        delta / distance, hits, distance, ~0, QueryTriggerInteraction.Ignore) : 0;
                    // A saturated unordered query must never draw a path through unknown cover.
                    if (count >= hits.Length) { HidePreview(); return; }
                    else
                    {
                        float nearest = distance + 1f;
                        for (int j = 0; j < count; j++)
                        {
                            Collider c = hits[j].collider;
                            if (c == null || c.transform.IsChildOf(transform) ||
                                AarisRivalHitReceiver.IsActiveSourceCollider(c) || hits[j].distance >= nearest) continue;
                            nearest = hits[j].distance;
                            next = hits[j].point + hits[j].normal * .015f;
                            normal = hits[j].normal;
                            HasImpact = true;
                        }
                    }
                    points[i] = next; used = i + 1; position = next;
                    if (HasImpact) break;
                }
                for (int i = used; i < SampleCount; i++) points[i] = position;
                VisiblePointCount = used;
                PredictedImpact = position;
                arc.SetPositions(points);
                arc.enabled = true;
                if (impact != null)
                {
                    impact.SetActive(HasImpact);
                    if (HasImpact) impact.transform.SetPositionAndRotation(position,
                        Quaternion.FromToRotation(Vector3.up, normal));
                }
            }
        }

        private bool BlockedRelease(Vector3 hand, Vector3 start)
        {
            for (int endpoint = 0; endpoint < 2; endpoint++)
            {
                int count = Physics.OverlapSphereNonAlloc(endpoint == 0 ? hand : start,
                    .15f, overlaps, ~0, QueryTriggerInteraction.Ignore);
                if (count >= overlaps.Length) return true;
                for (int i = 0; i < count; i++)
                    if (overlaps[i] != null && !overlaps[i].transform.IsChildOf(transform) &&
                        !AarisRivalHitReceiver.IsActiveSourceCollider(overlaps[i])) return true;
            }
            Vector3 delta = start - hand;
            int swept = Physics.SphereCastNonAlloc(hand, .15f, delta.normalized, hits,
                delta.magnitude, ~0, QueryTriggerInteraction.Ignore);
            if (swept >= hits.Length) return true;
            for (int i = 0; i < swept; i++)
                if (hits[i].collider != null && !hits[i].collider.transform.IsChildOf(transform) &&
                    !AarisRivalHitReceiver.IsActiveSourceCollider(hits[i].collider)) return true;
            return false;
        }

        public void ResetForNewMatch()
        {
            nextRefresh = 0f;
            HidePreview();
        }

        private void HidePreview()
        {
            // Only a completed prediction shows these visuals. Both the hidden
            // HUD and LateUpdate can request a reset every frame during flight.
            if (VisiblePointCount == 0) return;
            if (arc != null && arc.enabled) arc.enabled = false;
            if (impact != null && impact.activeSelf) impact.SetActive(false);
            HasImpact = false; VisiblePointCount = 0; PredictedImpact = Vector3.zero;
        }
        private void OnDisable() => ResetForNewMatch();
        private void OnDestroy()
        {
            if (material != null) Destroy(material);
            if (impactMesh != null) Destroy(impactMesh);
        }
    }
}
