using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Aaris.MapReview
{
    /// <summary>
    /// Scene-owned, prewarmed impact budget shared by all weapons and rivals.
    /// Four local slots cannot be stolen by bots; eight world slots drop new
    /// optional effects when busy. Every slot owns five native particles.
    /// Damage is already decided before a request reaches this component.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisCombatImpactPool : MonoBehaviour
    {
        private const int LocalSlots = 4;
        private const int WorldSlots = 8;
        private const int ParticlesPerSlot = 5;
        private const float MaximumImpactDistance = 75f;
        private sealed class Slot
        {
            internal ParticleSystem particles;
            internal ParticleSystemRenderer renderer;
            // Zero means prewarmed or already cleared. An elapsed, nonzero
            // deadline still owns particles until Update or a ring overwrite.
            internal float until;
        }

        private static AarisCombatImpactPool instance;
        private Slot[] slots = System.Array.Empty<Slot>();
        private Material dustMaterial, sparkMaterial;
        private Texture2D softParticle;
        private Transform observer;
        private int nextLocalSlot, nextWorldSlot;
        private uint variation = 0xC04BA715u;
        private bool ready, prewarmComplete;
        // A missing optional effect is a completed attempt, not a reason to
        // hold the real match forever. Emit still requires a usable pool.
        internal static bool Prewarmed => instance == null || instance.prewarmComplete;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { instance = null; }
        internal int DroppedWorldImpacts { get; private set; }
        internal int ReusedLocalImpacts { get; private set; }
        internal int Capacity => slots.Length;

        internal static void Prewarm(Transform listener)
        {
            if (listener == null) return;
            // Equipping a weapon can run before the player's Start callback.
            // The director owns the surface scan for that character. Binding
            // the shared effect pool must never walk the map on an equip.
            if (instance == null)
            {
                var root = new GameObject("Aaris Shared Prewarmed Combat Impacts");
                if (root.scene != listener.gameObject.scene)
                    SceneManager.MoveGameObjectToScene(root, listener.gameObject.scene);
                instance = root.AddComponent<AarisCombatImpactPool>();
            }
            instance.observer = listener;
        }

        private void Awake()
        {
            instance = this;
            // All four player slots stay reserved even on a small device.
            bool compact = AarisMobileStreamingFrameGate.IsConstrainedDevice();
            slots = new Slot[LocalSlots + (compact ? 4 : WorldSlots)];
            enabled = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Do not stack twelve native particle allocations/simulations on
            // the director's first aircraft/loading frame.
            StartCoroutine(PrewarmAcrossFrames());
#else
            // Native editor QA can emit immediately after constructing a pool.
            Gradient fade = PrepareMaterials(Resources.Load<Material>("AarisCombatImpactTemplate"));
            if (fade != null)
            {
                for (int i = 0; i < slots.Length; i++) CreateSlot(i, fade);
                ready = true;
            }
            prewarmComplete = true;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private IEnumerator PrewarmAcrossFrames()
        {
            yield return null;
            // The Resources material retains the exact particle shader variant.
            // Let its load share the same admission fence as other native work.
            ResourceRequest request = null;
            while (request == null)
            {
                request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Material>(
                    "AarisCombatImpactTemplate");
                if (request == null) yield return null;
            }
            yield return request;
            while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                AarisMobileStreamingFrameGate.Work.VisualIn, true)) yield return null;
            long startedAt = AarisMobileStreamingFrameGate.Timestamp();
            Gradient fade = PrepareMaterials(request.asset as Material);
            AarisMobileStreamingFrameGate.RecordMeasuredWork(
                AarisMobileStreamingFrameGate.Work.VisualIn, startedAt);
            if (fade == null) { prewarmComplete = true; yield break; }
            yield return null;
            for (int i = 0; i < slots.Length; i++)
            {
                while (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, true)) yield return null;
                startedAt = AarisMobileStreamingFrameGate.Timestamp();
                CreateSlot(i, fade);
                AarisMobileStreamingFrameGate.RecordMeasuredWork(
                    AarisMobileStreamingFrameGate.Work.VisualIn, startedAt);
                yield return null;
            }
            ready = true;
            prewarmComplete = true;
        }
#endif

        private Gradient PrepareMaterials(Material template)
        {
            // Plain URP Unlit ignores the particle color/fade and is not a
            // valid fallback if the retained particle template is unavailable.
            if (template == null || template.shader == null) return null;
            softParticle = CreateSoftParticle();
            dustMaterial = CreateMaterial(template, false);
            sparkMaterial = CreateMaterial(template, true);
            var fade = new Gradient();
            fade.SetKeys(new[] {
                    new GradientColorKey(Color.white, 0f),
                    new GradientColorKey(Color.white, 1f)
                }, new[] {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(1f, .07f),
                    new GradientAlphaKey(.7f, .45f),
                    new GradientAlphaKey(0f, 1f)
                });
            return fade;
        }

        private void CreateSlot(int i, Gradient fade)
        {
            var item = new GameObject("Prewarmed impact slot " + i);
            item.transform.SetParent(transform, false);
            var particles = item.AddComponent<ParticleSystem>();
            particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = particles.main;
            main.loop = false;
            main.playOnAwake = false;
            main.maxParticles = ParticlesPerSlot;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.startLifetime = .3f;
            main.startSpeed = 0f;
            main.startSize = .05f;
            main.gravityModifier = .1f;
            main.stopAction = ParticleSystemStopAction.None;
            main.useUnscaledTime = false;
            var emission = particles.emission;
            emission.enabled = false;
            var shape = particles.shape;
            shape.enabled = false;
            var fadeModule = particles.colorOverLifetime;
            fadeModule.enabled = true;
            fadeModule.color = fade;
            var renderer = item.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = dustMaterial;
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            renderer.enabled = false;
            // Populate/advance the native buffers now, while hidden. Merely
            // reserving a managed array would leave first-shot work deferred.
            particles.Emit(ParticlesPerSlot);
            particles.Simulate(.5f, false, false, false);
            particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            slots[i] = new Slot { particles = particles, renderer = renderer };
        }

        private Texture2D CreateSoftParticle()
        {
            const int size = 32;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "Aaris Prewarmed Soft Impact Alpha",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + .5f) / size * 2f - 1f;
                    float dy = (y + .5f) / size * 2f - 1f;
                    float radial = Mathf.Clamp01(1f - dx * dx - dy * dy);
                    pixels[y * size + x] = new Color32(255, 255, 255,
                        (byte)(radial * radial * 255f));
                }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private Material CreateMaterial(Material template, bool additive)
        {
            var material = new Material(template)
            {
                name = additive ? "Aaris Shared Metal Impact" : "Aaris Shared Surface Dust",
                enableInstancing = true,
                renderQueue = (int)RenderQueue.Transparent
            };
            material.SetOverrideTag("RenderType", "Transparent");
            if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", softParticle);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", softParticle);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", Color.white);
            if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
            if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_Blend")) material.SetFloat("_Blend", additive ? 2f : 0f);
            if (material.HasProperty("_SrcBlend")) material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend")) material.SetFloat("_DstBlend",
                (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            if (material.HasProperty("_SrcBlendAlpha")) material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            if (material.HasProperty("_DstBlendAlpha")) material.SetFloat("_DstBlendAlpha",
                (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
            if (material.HasProperty("_Cull")) material.SetFloat("_Cull", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            return material;
        }

        internal static void Emit(Vector3 point, Vector3 normal, AarisCombatSurface surface,
            bool playerShot)
        {
            if (instance == null || !instance.ready || instance.observer == null ||
                Time.timeScale <= 0f || !Finite(point) || !Finite(normal) ||
                (!playerShot && (point - instance.observer.position).sqrMagnitude >
                    MaximumImpactDistance * MaximumImpactDistance)) return;
            instance.EmitBounded(point, normal, surface, playerShot);
        }

        private static bool Finite(Vector3 value) =>
            !float.IsNaN(value.x) && !float.IsNaN(value.y) && !float.IsNaN(value.z) &&
            !float.IsInfinity(value.x) && !float.IsInfinity(value.y) && !float.IsInfinity(value.z);

        private float Next01()
        {
            variation = unchecked(variation * 1664525u + 1013904223u);
            return (variation & 0x00FFFFFFu) * (1f / 16777216f);
        }

        private void EmitBounded(Vector3 point, Vector3 normal, AarisCombatSurface surface,
            bool playerShot)
        {
            float now = Time.time;
            int index = -1;
            if (playerShot)
            {
                index = nextLocalSlot;
                nextLocalSlot = (nextLocalSlot + 1) % LocalSlots;
                if (slots[index].until > now) ReusedLocalImpacts++;
            }
            else
            {
                int worldCount = slots.Length - LocalSlots;
                for (int offset = 0; offset < worldCount; offset++)
                {
                    int candidate = LocalSlots + (nextWorldSlot + offset) % worldCount;
                    if (slots[candidate].until > now) continue;
                    index = candidate;
                    nextWorldSlot = (candidate - LocalSlots + 1) % worldCount;
                    break;
                }
                if (index < 0) { DroppedWorldImpacts++; return; }
            }
            Slot slot = slots[index];
            if (slot.until != 0f)
                slot.particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            bool metal = surface == AarisCombatSurface.Metal;
            slot.renderer.sharedMaterial = metal ? sparkMaterial : dustMaterial;
            slot.renderer.renderMode = metal ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
            slot.renderer.velocityScale = metal ? .055f : 0f;
            slot.renderer.lengthScale = metal ? .2f : 0f;
            slot.renderer.enabled = true;
            normal = normal.sqrMagnitude < .01f ? Vector3.up : normal.normalized;
            Vector3 tangent = Vector3.Cross(normal,
                Mathf.Abs(normal.y) > .9f ? Vector3.forward : Vector3.up).normalized;
            Vector3 bitangent = Vector3.Cross(normal, tangent);
            Color32 tint = Tint(surface);
            bool flesh = surface == AarisCombatSurface.Flesh;
            int count = metal ? 5 : 4;
            float lifetime = metal ? .13f : surface == AarisCombatSurface.Flesh ? .14f : .28f;
            slot.particles.Play(false);
            for (int i = 0; i < count; i++)
            {
                float speed = metal ? 1.8f + Next01() * 2f : .25f + Next01() * .65f;
                Vector3 direction = normal * (.55f + Next01() * .45f) +
                    tangent * (Next01() - .5f) + bitangent * (Next01() - .5f);
                bool concreteChip = surface == AarisCombatSurface.Concrete && i == 0;
                // A brief pale contact chip reads against a dark tactical vest;
                // the old three tiny dark motes disappeared on a phone screen.
                bool hitChip = flesh && i == 0;
                var particle = new ParticleSystem.EmitParams
                {
                    position = point + normal * .018f,
                    velocity = direction * speed + (metal ? Vector3.zero : Vector3.up * .1f),
                    startLifetime = hitChip ? .075f : lifetime * (.8f + Next01() * .2f),
                    startSize = hitChip ? .07f : metal || concreteChip ? .012f + Next01() * .01f :
                        flesh ? .035f + Next01() * .018f :
                        .055f + Next01() * .045f,
                    startColor = hitChip ? new Color32(255, 237, 173, 245) :
                        concreteChip ? new Color32(244, 207, 131, 205) : tint,
                    rotation = Next01() * 360f,
                    randomSeed = variation == 0 ? 1u : variation
                };
                slot.particles.Emit(particle, 1);
            }
            slot.until = now + lifetime + .035f;
            enabled = true;
        }

        private static Color32 Tint(AarisCombatSurface surface)
        {
            switch (surface)
            {
                case AarisCombatSurface.Metal: return new Color32(255, 214, 124, 235);
                case AarisCombatSurface.Dirt: return new Color32(131, 104, 70, 156);
                case AarisCombatSurface.Grass: return new Color32(113, 119, 68, 148);
                case AarisCombatSurface.Flesh: return new Color32(133, 31, 29, 191);
                case AarisCombatSurface.Wood: return new Color32(155, 115, 68, 170);
                case AarisCombatSurface.Water: return new Color32(171, 204, 213, 136);
                default: return new Color32(162, 159, 143, 162);
            }
        }

        private static void Retire(Slot slot)
        {
            slot.renderer.enabled = false;
            slot.particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            slot.until = 0f;
        }

        private void Update()
        {
            if (!ready) { enabled = false; return; }
            bool alive = false;
            float now = Time.time;
            for (int i = 0; i < slots.Length; i++)
            {
                Slot slot = slots[i];
                if (slot.until == 0f) continue;
                if (now >= slot.until) Retire(slot);
                else alive = true;
            }
            if (!alive) enabled = false;
        }

        private void OnDisable()
        {
            // Going idle also invokes OnDisable. Only an external disable can
            // leave live effects here. Android may still be creating slots.
            for (int i = 0; i < slots.Length; i++)
            {
                Slot slot = slots[i];
                if (slot != null && slot.until != 0f) Retire(slot);
            }
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
            if (dustMaterial != null) Destroy(dustMaterial);
            if (sparkMaterial != null) Destroy(sparkMaterial);
            if (softParticle != null) Destroy(softParticle);
        }
    }
}
