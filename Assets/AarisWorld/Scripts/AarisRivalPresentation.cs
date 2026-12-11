using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    /// <summary>
    /// One match-owned batch of soft foot contacts. No per-bot GameObject,
    /// Renderer, material clone, shadow pass or per-frame managed allocation.
    /// Native surface probes run at most twice per frame and 4Hz per visible
    /// grounded actor. Hidden/airborne/remote contacts are rejected individually.
    /// </summary>
    internal sealed class AarisRivalPresentation : IDisposable
    {
        private readonly Matrix4x4[] drawMatrices;
        private readonly Vector3[] groundPoints, groundNormals, positions;
        private readonly Transform[] actors, leftFeet, rightFeet;
        private readonly float[] leftAnkleClearance, rightAnkleClearance;
        private readonly float[] nextProbe, eligibleUntil, distancesSquared;
        private readonly bool[] grounded;
        private readonly RaycastHit[] groundHits = new RaycastHit[12];
        private readonly bool supported;
        private Mesh mesh;
        private Material material;
        private float latestContactExpiry;
        private int probeFrame = -1, probesThisFrame;
        internal int LastDrawCount { get; private set; }
        internal int LastProbeCount => probesThisFrame;

        internal AarisRivalPresentation(int capacity)
        {
            drawMatrices = new Matrix4x4[capacity * 2];
            groundPoints = new Vector3[capacity];
            groundNormals = new Vector3[capacity];
            positions = new Vector3[capacity];
            actors = new Transform[capacity];
            leftFeet = new Transform[capacity];
            rightFeet = new Transform[capacity];
            leftAnkleClearance = new float[capacity];
            rightAnkleClearance = new float[capacity];
            distancesSquared = new float[capacity];
            nextProbe = new float[capacity];
            eligibleUntil = new float[capacity];
            grounded = new bool[capacity];
            supported = SystemInfo.supportsInstancing;
            if (!supported) return; // Existing native PBR shadows remain intact.
            // A build-included instancing-enabled template keeps this shader's
            // INSTANCING_ON variants under the project's StripUnused setting.
            // A runtime-only material cannot establish that build dependency.
            Material template = Resources.Load<Material>("AarisRivalContactMaterial");
            if (template == null || template.shader == null || !template.shader.isSupported) return;
            material = new Material(template)
            {
                name = "Aaris shared soft rival foot contact",
                enableInstancing = true,
                hideFlags = HideFlags.HideAndDontSave
            };
            // Match the existing player contact receiver: authored road
            // overlays rise up to 12 cm above their TerrainCollider. A zero
            // depth tolerance hides the otherwise valid stamp beneath roads.
            material.SetFloat("_ReceiverDepthBias", .13f);
            mesh = AarisSubjectContacts.CreateContactMesh();
        }

        // Cache actual Humanoid ankles when the rig is prepared, never search
        // its hierarchy during drawing. The unrigged far LOD keeps one stamp.
        internal void BindFeet(int slot, Transform left, Transform right,
            float leftClearance = .075f, float rightClearance = .075f)
        {
            if (slot < 0 || slot >= leftFeet.Length) return;
            leftFeet[slot] = left; rightFeet[slot] = right;
            leftAnkleClearance[slot] = leftClearance;
            rightAnkleClearance[slot] = rightClearance;
        }

        internal void Clear(int slot)
        {
            if (slot < 0 || slot >= eligibleUntil.Length) return;
            eligibleUntil[slot] = 0f;
            grounded[slot] = false;
            actors[slot] = null;
        }

        internal void UpdateContact(int slot, Transform actor, Vector3 position,
            bool eligible, float playerDistanceSqr, float now)
        {
            if (slot < 0 || slot >= eligibleUntil.Length) return;
            if (!supported || material == null || !eligible)
            {
                Clear(slot);
                return;
            }
            actors[slot] = actor;
            positions[slot] = position;
            distancesSquared[slot] = playerDistanceSqr;
            eligibleUntil[slot] = now + .12f;
            latestContactExpiry = Mathf.Max(latestContactExpiry, eligibleUntil[slot]);
            // Submission never spends the shared probe budget. LateUpdate
            // selects the oldest due contacts across the complete visible set,
            // so fixed bot Update order cannot starve later roster slots.
        }

        private void ProbePendingContacts(float now, int frame)
        {
            if (probeFrame != frame)
            {
                probeFrame = frame;
                probesThisFrame = 0;
            }
            if (probesThisFrame >= 2 || now >= latestContactExpiry) return;
            int first = -1, second = -1;
            for (int i = 0; i < eligibleUntil.Length; i++)
            {
                if (eligibleUntil[i] <= now || nextProbe[i] > now) continue;
                if (first < 0 || nextProbe[i] < nextProbe[first])
                {
                    second = first;
                    first = i;
                }
                else if (second < 0 || nextProbe[i] < nextProbe[second]) second = i;
            }
            if (first >= 0) ProbeDue(first, now);
            if (second >= 0 && probesThisFrame < 2) ProbeDue(second, now);
        }

        private void ProbeDue(int slot, float now)
        {
            probesThisFrame++;
            nextProbe[slot] = now + .25f;
            ProbeSurface(slot);
        }

        private void ProbeSurface(int slot)
        {
            grounded[slot] = false;
            Transform actor = actors[slot];
            Ray ray = new Ray(positions[slot] + Vector3.up * .5f, Vector3.down);
            int count = Physics.RaycastNonAlloc(ray, groundHits, .9f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            // A saturated unordered result cannot prove the nearest floor.
            float nearest = float.PositiveInfinity;
            if (count >= groundHits.Length) return;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = groundHits[i];
                Collider collider = hit.collider;
                if (collider == null || collider is CharacterController ||
                    AarisRivalHitReceiver.IsQueryReceiver(collider) ||
                    (actor != null && collider.transform.IsChildOf(actor)) ||
                    hit.normal.y < .65f || hit.distance >= nearest) continue;
                nearest = hit.distance;
                groundPoints[slot] = hit.point;
                groundNormals[slot] = hit.normal;
                grounded[slot] = true;
            }
        }

        private bool PrepareContactMatrix(int slot, int drawIndex)
        {
            if (!grounded[slot]) return false;
            Vector3 position = positions[slot];
            Vector3 normal = groundNormals[slot], sample = groundPoints[slot];
            float sampleDx = position.x - sample.x, sampleDz = position.z - sample.z;
            if (sampleDx * sampleDx + sampleDz * sampleDz > 1.5f * 1.5f)
            {
                // A teleport or delayed probe cannot carry a contact patch
                // onto an untested bridge edge or another floor. Keep its old
                // due deadline so this invalidation cannot jump the fair queue.
                grounded[slot] = false;
                return false;
            }
            // Between probes follow the sampled tangent plane, retaining the
            // current x/z under the actual capsule; never slide a stationary blob.
            float groundY = sample.y - (normal.x * (position.x - sample.x) +
                normal.z * (position.z - sample.z)) / normal.y;
            if (Mathf.Abs(position.y - groundY) > .22f)
            {
                grounded[slot] = false;
                return false;
            }
            float fade = Mathf.Clamp01((65f - Mathf.Sqrt(distancesSquared[slot])) / 15f);
            drawMatrices[drawIndex] = Matrix4x4.TRS(new Vector3(position.x, groundY + .018f, position.z),
                Quaternion.FromToRotation(Vector3.up, normal),
                new Vector3(.86f * fade, 1f, .66f * fade));
            return true;
        }

        private bool PrepareFootMatrix(int slot, Transform foot, float ankleClearance, int drawIndex)
        {
            if (foot == null) return false;
            Vector3 position = foot.position, sample = groundPoints[slot], normal = groundNormals[slot];
            float dx = position.x - sample.x, dz = position.z - sample.z;
            if (dx * dx + dz * dz > 2.0f * 2.0f) return false;
            float floor = sample.y - (normal.x * dx + normal.z * dz) / normal.y;
            // Humanoid ankle pivots sit inside the boot, up to 24 cm above
            // its sole in the normalized tactical rig. Fade from the cached
            // idle sole clearance, not the raw ankle height; otherwise a
            // planted boot incorrectly loses almost its entire contact.
            // Use the same normal distance as the live foot solver, so a
            // planted boot on a slope does not fade merely from its vertical
            // ankle height increasing with the support-plane inclination.
            float gap = Vector3.Dot(position - sample, normal) - ankleClearance;
            if (gap < -.08f || gap > .25f) return false;
            float distanceFade = Mathf.Clamp01((65f - Mathf.Sqrt(distancesSquared[slot])) / 15f);
            float contact = distanceFade * Mathf.InverseLerp(.25f, .05f, gap);
            if (contact < .04f) return false;
            Transform actor = actors[slot];
            Vector3 forward = Vector3.ProjectOnPlane(actor != null ? actor.forward : Vector3.forward, normal);
            if (forward.sqrMagnitude < .0001f) return false;
            drawMatrices[drawIndex] = Matrix4x4.TRS(new Vector3(position.x, floor + .018f, position.z),
                Quaternion.LookRotation(forward, normal), new Vector3(.27f * contact, 1f, .39f * contact));
            return true;
        }

        internal void Draw(Camera camera, float now)
        {
            LastDrawCount = 0;
            if (!supported || material == null || mesh == null || camera == null ||
                !camera.isActiveAndEnabled) return;
            ProbePendingContacts(now, Time.frameCount);
            if (now >= latestContactExpiry) return;
            // Graphics instancing performs group culling. Visibility/grounding
            // is checked for EACH rival before adding it to this batch.
            for (int i = 0; i < eligibleUntil.Length; i++)
            {
                if (eligibleUntil[i] <= now || !PrepareContactMatrix(i, LastDrawCount)) continue;
                if (leftFeet[i] != null && rightFeet[i] != null)
                {
                    if (PrepareFootMatrix(i, leftFeet[i], leftAnkleClearance[i], LastDrawCount)) LastDrawCount++;
                    if (PrepareFootMatrix(i, rightFeet[i], rightAnkleClearance[i], LastDrawCount)) LastDrawCount++;
                }
                else LastDrawCount++;
            }
            if (LastDrawCount == 0) return;
            Graphics.DrawMeshInstanced(mesh, 0, material, drawMatrices, LastDrawCount,
                null, ShadowCastingMode.Off, false, 0, camera, LightProbeUsage.Off);
        }

        private static void DestroyOwned(UnityEngine.Object resource)
        {
            if (resource == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying) { UnityEngine.Object.DestroyImmediate(resource); return; }
#endif
            UnityEngine.Object.Destroy(resource);
        }

        public void Dispose()
        {
            DestroyOwned(mesh);
            DestroyOwned(material);
            mesh = null;
            material = null;
            LastDrawCount = 0;
        }
    }
}
