using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Aaris.MapReview
{
    // Balanced Aaris game values. These are NOT reverse-engineered values
    // from any commercial game. The only source of tuning is the local JSON.
    [Serializable]
    public sealed class AarisWeaponSpec
    {
        public string id, displayName, modelResource;
        [NonSerialized] private string ammoHintDisplayName, ammoHintLabel;
        // Every crate using this definition shares its presentation text.
        // Public specs can still be renamed by tooling without stale hints.
        internal string AmmoHintLabel
        {
            get
            {
                if (ammoHintLabel == null || ammoHintDisplayName != displayName)
                {
                    ammoHintDisplayName = displayName;
                    ammoHintLabel = displayName + " AMMO";
                }
                return ammoHintLabel;
            }
        }
        // An offline-baked presentation may consolidate the original static
        // parts. Keep modelResource as the authored finish/import identity.
        // All loading and caching use this optional visual resource instead.
        public string presentationResource;
        public string VisualResource => string.IsNullOrEmpty(presentationResource)
            ? modelResource : presentationResource;
        public string category;
        public bool automatic;
        public int rpm, magazineSize, reserveAmmo, pellets;
        public float damage, rangeMetres, spreadDegrees, recoilPitchDegrees;
        // Per-weapon critical hit balance. Old scene/test specs default to 1.75x.
        public float headshotMultiplier = 1.75f;
        // Total damage to a rival from either shooter when every pellet of a round lands.
        // Older definitions use their original damage up to the same ceiling.
        public float rivalRoundDamage, rivalHeadshotRoundDamage;
        internal float RivalPelletDamage(bool headshot, float originalDamage)
        {
            float roundDamage = headshot ? rivalHeadshotRoundDamage : rivalRoundDamage;
            int count = Mathf.Max(1, pellets);
            if (!(roundDamage > 0f)) roundDamage = originalDamage * count;
            // Fourteen perfect rounds can remove at most 196 of 200 HP.
            return Mathf.Min(14f, roundDamage) / count;
        }

        // "weight" is the authored LOOT SELECTION weight, not kilograms.
        // Keep physical presentation inertia separate so changing gun feel never
        // silently changes spawn distribution.
        public float reloadSeconds, adsFov, weight;
        // Authored optical tiers: 0 = iron/hip, 1 = normal, 2/4/6 = magnification.
        public int scopePower;
        public string ScopeLabel => scopePower == 6 ? "6X" : scopePower == 4 ? "4X" : scopePower == 2 ? "2X" :
            scopePower == 1 ? "NORMAL" : "NO SCOPE";
        public float handlingMassKg = 3.6f;
        public Vector3 handOffset = new Vector3(0.02f, 0f, 0.02f);
        public Vector3 handRotation = new Vector3(0f, 90f, 0f);
        public float handScale = 1f;
        // Physical weapon length in metres. Imported FBX pivots and units are
        // not reliable; both floor pickup and hand equip use this single value.
        public float presentationLengthMetres = 0.86f;

        public float ShotInterval => 60f / Mathf.Max(1, rpm);

        public bool Valid =>
            !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(modelResource) &&
            rpm >= 20 && rpm <= 1300 && magazineSize > 0 && magazineSize <= 250 &&
            reserveAmmo >= 0 && damage > 0f && damage <= 250f &&
            headshotMultiplier >= 1f && headshotMultiplier <= 4f &&
            rangeMetres >= 5f && rangeMetres <= 1000f &&
            spreadDegrees >= 0f && spreadDegrees <= 12f &&
            recoilPitchDegrees >= 0f && recoilPitchDegrees <= 20f &&
            pellets >= 1 && pellets <= 16 && reloadSeconds >= 0.1f &&
            reloadSeconds <= 12f && adsFov >= 8f && adsFov <= 65f &&
            (scopePower == 0 || scopePower == 1 || scopePower == 2 || scopePower == 4 || scopePower == 6) &&
            weight > 0f && handlingMassKg >= 0.45f && handlingMassKg <= 8.0f &&
            handScale > 0f && handScale <= 12f &&
            presentationLengthMetres >= 0.18f && presentationLengthMetres <= 1.4f;
    }

    [Serializable]
    internal sealed class AarisWeaponCatalogDocument
    {
        public AarisWeaponSpec[] weapons;
    }

    /// <summary>
    /// Reads a versioned local text asset once at match start. No remote
    /// downloads, no duplicated per-weapon shooting scripts.
    /// </summary>
    public static class AarisWeaponCatalog
    {
        private static AarisWeaponSpec[] specs;
        // One cached reference per authored local weapon model: do not perform
        // asset lookups while the player is firing or exchanging floor loot.
        // These are prefab references, not duplicate live GameObjects.
        private static readonly Dictionary<string, GameObject> modelCache =
            new Dictionary<string, GameObject>(8, StringComparer.Ordinal);
        // Retain support for legacy flat-library models alongside the current
        // PBR imports and authored pistol. Tune each shared legacy material
        // once per domain, without per-instance/per-frame copies.
        private static readonly HashSet<Material> tunedFlatMaterials =
            new HashSet<Material>();
        private static readonly int MetallicId = Shader.PropertyToID("_Metallic");
        private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        public static bool Ready => specs != null && specs.Length > 0;
        // Read-only view for match-loading presentation prewarm. Consumers must
        // not trigger model imports from a hit, equip or camera-entry frame.
        internal static IReadOnlyList<AarisWeaponSpec> LoadedSpecs => specs;
        // Once per cold Android import; -1 if not yet attempted.
        internal static float AndroidDefinitionParseMs { get; private set; } = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetAndroidImportTiming() { AndroidDefinitionParseMs = -1f; }

        private static void TuneFlatWeaponSurfaces(GameObject prefab)
        {
            if (prefab == null) return;
            Renderer[] renderers = prefab.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Material[] materials = renderers[i].sharedMaterials;
                for (int j = 0; j < materials.Length; j++)
                {
                    Material material = materials[j];
                    if (material == null ||
                        material.name.IndexOf("PCL_Flat", StringComparison.OrdinalIgnoreCase) < 0 ||
                        !tunedFlatMaterials.Add(material))
                        continue;

                    // These are shared Resources materials, so this improves
                    // held + floor guns together without allocating copies.
                    material.enableInstancing = true;
                    string label = material.name;
                    float metallic = 0.10f, smoothness = 0.27f;
                    if (label.IndexOf("Brown", StringComparison.OrdinalIgnoreCase) >= 0)
                    { metallic = 0.02f; smoothness = 0.22f; }
                    else if (label.IndexOf("Blue", StringComparison.OrdinalIgnoreCase) >= 0)
                    { metallic = 0.06f; smoothness = 0.30f; }
                    else if (label.IndexOf("Grey_Light", StringComparison.OrdinalIgnoreCase) >= 0)
                    { metallic = 0.48f; smoothness = 0.44f; }
                    else if (label.IndexOf("Grey_Darker", StringComparison.OrdinalIgnoreCase) >= 0)
                    { metallic = 0.22f; smoothness = 0.31f; }
                    else if (label.IndexOf("Grey_Dark", StringComparison.OrdinalIgnoreCase) >= 0)
                    { metallic = 0.30f; smoothness = 0.36f; }
                    else if (label.IndexOf("Black_Lighter", StringComparison.OrdinalIgnoreCase) >= 0)
                    { metallic = 0.18f; smoothness = 0.34f; }
                    else if (label.IndexOf("White", StringComparison.OrdinalIgnoreCase) >= 0)
                    { metallic = 0.12f; smoothness = 0.32f; }

                    if (material.HasProperty(MetallicId))
                        material.SetFloat(MetallicId, metallic);
                    if (material.HasProperty(SmoothnessId))
                        material.SetFloat(SmoothnessId, smoothness);
                }
            }
        }

        private static AarisWeaponSpec[] ReadDefinitions(
            TextAsset asset = null, bool allowSynchronousFallback = true)
        {
            // Editor/essential synchronous callers retain their old route.
            // Android match prewarm supplies the resolved TextAsset directly:
            // on a missing async asset it must fail closed, not trigger a
            // blocking Resources.Load retry on the next rendered frame.
            if (asset == null && allowSynchronousFallback)
                asset = Resources.Load<TextAsset>("AarisWeapons/weapon_catalog");
            if (asset == null)
            {
                Debug.LogError("Aaris: missing embedded AarisWeapons/weapon_catalog.json.");
                return null;
            }
            try
            {
                var doc = JsonUtility.FromJson<AarisWeaponCatalogDocument>(asset.text);
                if (doc == null || doc.weapons == null || doc.weapons.Length == 0)
                    throw new FormatException("Empty weapon catalog.");
                for (int i = 0; i < doc.weapons.Length; i++)
                {
                    if (doc.weapons[i] == null || !doc.weapons[i].Valid)
                        throw new FormatException("Invalid weapon entry at " + i);
                    for (int j = 0; j < i; j++)
                        if (doc.weapons[i].id == doc.weapons[j].id)
                            throw new FormatException("Duplicate weapon identifier.");
                    // Build shared labels during catalog loading, before a
                    // nearby crate first requests an ammunition-only hint.
                    _ = doc.weapons[i].AmmoHintLabel;
                }
                return doc.weapons;
            }
            catch (Exception e)
            {
                Debug.LogError("Aaris: invalid local weapon catalog: " + e.Message);
                return null;
            }
        }

        private static void AddUsableModel(AarisWeaponSpec spec, GameObject prefab,
            List<AarisWeaponSpec> available)
        {
            // A bad import removes only its own type from the weighted catalog.
            if (prefab == null || prefab.GetComponentInChildren<Renderer>(true) == null)
            {
                Debug.LogWarning("Aaris: unavailable local weapon model; skipping " + spec.id);
                return;
            }
            if (!modelCache.TryGetValue(spec.VisualResource, out GameObject cached) || cached == null)
            {
                TuneFlatWeaponSurfaces(prefab);
                modelCache[spec.VisualResource] = prefab;
            }
            available.Add(spec);
        }

        private static bool CommitModels(List<AarisWeaponSpec> available)
        {
            if (available.Count == 0)
            {
                Debug.LogError("Aaris: no usable local weapon models.");
                return false;
            }
            specs = available.ToArray();
            return true;
        }

        public static bool TryLoad()
        {
            if (Ready) return true;
            var definitions = ReadDefinitions();
            if (definitions == null) return false;
            var available = new List<AarisWeaponSpec>(definitions.Length);
            foreach (var spec in definitions)
            {
                if (!modelCache.TryGetValue(spec.VisualResource, out GameObject prefab) || prefab == null)
                    prefab = Resources.Load<GameObject>(spec.VisualResource);
                AddUsableModel(spec, prefab, available);
            }
            return CommitModels(available);
        }

        internal static IEnumerator LoadForMatchAsync()
        {
            if (Ready) yield break;
#if UNITY_ANDROID && !UNITY_EDITOR
            ResourceRequest definitionsRequest = Resources.LoadAsync<TextAsset>(
                "AarisWeapons/weapon_catalog");
            // Essential weapon definitions outrank optional environment art.
            definitionsRequest.priority = 0;
            AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(definitionsRequest);
            yield return definitionsRequest;
            if (Ready) yield break;
            // Parse the small JSON catalog away from its native completion
            // and the first heavy weapon prefab import frame.
            AarisMobileStreamingFrameGate.ReserveNextFrameForEssentialJsonParse();
            yield return null;
            double parseStarted = Time.realtimeSinceStartupAsDouble;
            var definitions = ReadDefinitions(
                definitionsRequest.asset as TextAsset, false);
            AndroidDefinitionParseMs = (float)((Time.realtimeSinceStartupAsDouble -
                parseStarted) * 1000d);
#else
            var definitions = ReadDefinitions();
#endif
            if (definitions == null) yield break;
            var available = new List<AarisWeaponSpec>(definitions.Length);
            foreach (var spec in definitions)
            {
                if (!modelCache.TryGetValue(spec.VisualResource, out GameObject prefab) || prefab == null)
                {
                    ResourceRequest request = Resources.LoadAsync<GameObject>(spec.VisualResource);
#if UNITY_ANDROID && !UNITY_EDITOR
                    AarisMobileStreamingFrameGate.TrackEssentialWeaponLoad(request);
#endif
                    yield return request;
                    if (Ready) yield break; // A synchronous caller completed the same catalog.
                    prefab = request.asset as GameObject;
                }
                AddUsableModel(spec, prefab, available);
                // Give Unity a frame before integrating the next model.
                yield return null;
                if (Ready) yield break;
            }
            CommitModels(available);
        }

        public static GameObject ModelFor(AarisWeaponSpec spec)
        {
            if (spec == null || !TryLoad()) return null;
            if (modelCache.TryGetValue(spec.VisualResource, out GameObject prefab) &&
                prefab != null) return prefab;
            // Only a domain reload/re-import should reach this path after boot.
            prefab = Resources.Load<GameObject>(spec.VisualResource);
            if (prefab != null)
            {
                TuneFlatWeaponSurfaces(prefab);
                modelCache[spec.VisualResource] = prefab;
            }
            return prefab;
        }

        public static AarisWeaponSpec Get(string id)
        {
            if (!TryLoad()) return null;
            foreach (var spec in specs)
                if (string.Equals(spec.id, id, StringComparison.Ordinal)) return spec;
            return null;
        }

        public static AarisWeaponSpec Select(ref uint rng, bool indoor)
        {
            if (!TryLoad()) return null;
            float total = 0f;
            foreach (var spec in specs)
                total += indoor ? spec.weight : spec.weight * (spec.category == "Sniper" ? 0.2f : 1f);
            float roll = AarisWeaponRandom.Next01(ref rng) * total;
            foreach (var spec in specs)
            {
                roll -= indoor ? spec.weight : spec.weight *
                    (spec.category == "Sniper" ? 0.2f : 1f);
                if (roll <= 0f) return spec;
            }
            return specs[specs.Length - 1];
        }
    }

    /// <summary>Self-contained xorshift32, isolated from UnityEngine.Random.</summary>
    public static class AarisWeaponRandom
    {
        public static uint Next(ref uint state)
        {
            if (state == 0) state = 0x9E3779B9u;
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }
        public static float Next01(ref uint state) => (Next(ref state) & 0xFFFFFFu) / 16777216f;
    }
}
