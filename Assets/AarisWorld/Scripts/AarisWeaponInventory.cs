using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace Aaris.MapReview
{
    /// <summary>
    /// Two physical weapon slots: one held and one back-holstered.
    /// Picking up a third weapon drops only the replaced hand slot, retaining
    /// magazine/reload state. Fist mode leaves both guns visibly holstered.
    /// Model roots stay under the player to avoid imported bone-scale errors.
    /// </summary>
    // Run after AarisCharacterVisual (order +200): its Playables update
    // the hand bones before this class places the gun at that pose.
    [DefaultExecutionOrder(310)]
    [DisallowMultipleComponent, RequireComponent(typeof(AarisBattleActions))]
    public sealed class AarisWeaponInventory : MonoBehaviour
    {
        private AarisEquippedGun equipped, stowed;
        private AarisEquippedGun preparedEffects;
        private int preparedSteps;
        private float nextEffectsStep;
        private Transform weaponRoot, stowedRoot;
        private AarisBattleActions combat;
        private AarisThirdPersonPlayer motor;
        private AarisWeaponLootWorld lootWorld;
        private AarisOfflineTacticalHUD tacticalHud;
        private Transform hand, chest, leftUpperArm, leftForearm, leftHand;
        private Transform holsterHips, holsterNeck;
        // Equipped meshes are measured once before publication. Keep that
        // complete receiver/stock/magazine envelope with the actual root so
        // swapping slots never needs renderer or hierarchy queries in LateUpdate.
        private struct BackWeaponFit
        {
            internal Bounds right;
            internal Bounds left;
            internal float rightStockX, leftStockX;
            internal Transform model;
            internal Vector3 modelPosition;
            internal Quaternion modelRotation;
        }
        private readonly Dictionary<Transform, BackWeaponFit> backWeaponFits =
            new Dictionary<Transform, BackWeaponFit>(3);
        private struct BackSurfaceSample
        {
            internal BoneWeight weights;
            internal Vector3 local0, local1, local2, local3;
        }
        private Transform[] backSurfaceBones;
        private Matrix4x4[] backSurfaceMatrices;
        private BackSurfaceSample[] backSurfaceSamples;
        private Vector3[] backSurfaceWorld;
        private int backSurfaceLow, backSurfaceHigh, backSurfaceRight, backSurfaceLeft;
        private int backSurfaceFrame = -1;
        private bool backSurfaceFrameValid;
        private Vector3 backSurfaceOrigin;
        private Quaternion backSurfaceRotation;
        private float backSurfacePlane;
        // A Humanoid chest's bind-axis can differ by 90/180 degrees from
        // player-forward. Calibrate once per imported rig before positioning
        // crossed back weapons in the animated torso's corrected world basis.
        private Transform calibratedChest;
        private Quaternion chestToRootRestRotation;
        private Transform leftThumb, leftMiddle, rightThumb;
        private Transform rightUpperArm, rightForearm;
        private readonly Transform[] rightGripDigits = new Transform[12];
        private readonly Transform[] leftGripDigits = new Transform[12];
        private bool fingerRigResolved;
        private CharacterController capsule;
        private float nextRigSearch;
        private bool aiming, fistMode, weaponInputSuspended;
        private int equippedSlot;
        private GameObject medkitModel, fragModel, glooCanisterModel, heldSupplyModel;
        private Transform supplySlingRoot;
        private float sprintReadyBlend;
        // Lightweight third-person weapon inertia. These are visual-only
        // values: hitscan authority stays camera-aligned and no Rigidbody or
        // Animation Rigging graph is added for the local player's firearm.
        private Quaternion previousAimRotation;
        private bool weaponMotionReady;
        private Vector3 smoothedWeaponSway;
        private float visualRecoilDegrees;
        private int viewStepFrame = -1;
        private float visualRecoilVelocity, visualKickback, visualKickbackVelocity;
        private static Material smgFinish, assaultFinish, battleFinish,
            sniperFinish, shotgunFinish;
        // One shared URP PBR material per locally vendored textured firearm.
        // The same imported maps and base finish are reused for held, stowed
        // and floor instances, with identical tint and roughness across handoff.
        private static readonly Dictionary<(string folder, string stem, bool marksman), Material> pbrFinishCache =
            new Dictionary<(string, string, bool), Material>(8);
        // One converted URP material per imported flat-shaded source slot.
        // Reused by every pickup/equip instance so extra visual separation
        // does not become per-gun memory churn.
        private static readonly Dictionary<Material, Material> weaponFinishCache =
            new Dictionary<Material, Material>();
        // A complete humanoid carries the equipped gun at low-ready while sprinting;
        // incomplete rigs keep the established safe back-holster fallback.
        public bool IsSprintLowReady { get; private set; }
        public bool IsSprintHolstered { get; private set; }

        public AarisEquippedGun Current => equipped;
        internal AarisEquippedGun Stowed => stowed;
        public bool Aiming => aiming;
        public bool HasGun => equipped != null && equipped.Configured && !fistMode;
        internal int ActiveScopePower => aiming && HasGun ? equipped.Spec.scopePower : 0;
        // Optics reflect the same paused/vehicle/flight handoff as real fire input.
        internal bool CanShowCombatReticle => HasGun && AcceptsPlayerWeaponInput;
        public bool HasStowedGun => stowed != null && stowed.Configured;
        public bool HasAnyGun => equipped != null && equipped.Configured;
        public bool FistMode => fistMode;
        public bool RequiresExchangeDrop => equipped != null && stowed != null;
        internal int SelectedSlot => HasGun ? equippedSlot : -1;
        internal AarisEquippedGun GunInSlot(int slot) =>
            slot == equippedSlot ? equipped : slot == 1 - equippedSlot ? stowed : null;

        internal bool ShowWeaponControls => AcceptsPlayerWeaponInput;
        internal AarisWeaponPickup NearbyWeapon => lootWorld != null ? lootWorld.ManualPickup : null;
        internal bool CratePickupAvailable => AcceptsPlayerWeaponInput &&
            AarisDeathCrateWorld.HasPickupNear(transform);
        internal AarisSupplyKind? NearbySupply => tacticalHud != null ? tacticalHud.DisplayedSupply : null;

        // Do not leave a seemingly live PICK while the input owner is paused.
        public bool PickupAvailable => AcceptsPlayerWeaponInput &&
            ((lootWorld != null && lootWorld.HasPickupInRange) ||
             AarisDeathCrateWorld.HasPickupNear(transform) ||
             (tacticalHud != null && tacticalHud.HasManualSupply));

        private static bool HasAuthoredTexture(Material material)
        {
            if (material == null) return false;
            Texture texture = null;
            if (material.HasProperty("_BaseMap"))
                texture = material.GetTexture("_BaseMap");
            if (texture == null && material.mainTexture != null)
                texture = material.mainTexture;
            return texture != null && texture != Texture2D.whiteTexture;
        }

        // Current bundled CC0 firearms are textureless/flat-shaded. Give those
        // meshes a physically plausible shared URP finish, while leaving any
        // future authored PBR/textured replacement completely untouched.
        private static Material CreateWeaponFinish(ref Material cached,
            string label, Color baseColor, float metallic, float smoothness)
        {
            if (cached != null) return cached;
            Shader shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = AarisShaderCache.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) return null;
            cached = new Material(shader) { name = "AarisWeaponFinish_" + label };
            if (cached.HasProperty("_BaseColor"))
                cached.SetColor("_BaseColor", baseColor);
            else cached.color = baseColor;
            if (cached.HasProperty("_Metallic")) cached.SetFloat("_Metallic", metallic);
            if (cached.HasProperty("_Smoothness")) cached.SetFloat("_Smoothness", smoothness);
            cached.enableInstancing = true;
            return cached;
        }

        private static Material CreatePbrFinish(string label,
            string resourceFolder, string stem, bool marksmanFinish = false)
        {
            if (string.IsNullOrEmpty(resourceFolder) || string.IsNullOrEmpty(stem))
                return null;
            // Most floor and held models use an already prepared finish.
            // Build resource path strings only on an actual cache miss.
            var cacheKey = (resourceFolder, stem, marksmanFinish);
            if (pbrFinishCache.TryGetValue(cacheKey, out Material cached) &&
                cached != null)
                return cached;

            var paths = PbrTexturePaths(resourceFolder, stem, marksmanFinish);
            Texture2D baseColor = Resources.Load<Texture2D>(paths.color);
            Texture2D normal = Resources.Load<Texture2D>(paths.normal);
            Texture2D metallicSmoothness = Resources.Load<Texture2D>(paths.packed);
            if (baseColor == null || normal == null || metallicSmoothness == null)
                return null;

            Shader shader = AarisShaderCache.Find("Aaris/Mobile Subject Lit");
            if (shader == null || !shader.isSupported)
                shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader =
                AarisShaderCache.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) return null;
            var material = new Material(shader)
            {
                name = "AarisWeaponPBR_" + label,
                enableInstancing = true
            };
            if (shader.name == "Aaris/Mobile Subject Lit")
                material.EnableKeyword("_AARIS_WEAPON_FINISH");
            if (material.HasProperty("_BaseMap"))
                material.SetTexture("_BaseMap", baseColor);
            else material.mainTexture = baseColor;
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", stem == "BattleRifle_Drum"
                    ? new Color(.55f, .60f, .64f) : Color.white);
            if (material.HasProperty("_BumpMap"))
            {
                material.SetTexture("_BumpMap", normal);
                material.EnableKeyword("_NORMALMAP");
                if (material.HasProperty("_BumpScale"))
                    material.SetFloat("_BumpScale", 1f);
            }
            if (material.HasProperty("_MetallicGlossMap"))
            {
                material.SetTexture("_MetallicGlossMap", metallicSmoothness);
                material.EnableKeyword("_METALLICSPECGLOSSMAP");
                if (material.HasProperty("_Metallic"))
                    material.SetFloat("_Metallic", 1f);
                if (material.HasProperty("_Smoothness"))
                    material.SetFloat("_Smoothness", 1f);
                if (material.HasProperty("_SmoothnessTextureChannel"))
                    material.SetFloat("_SmoothnessTextureChannel", 0f);
            }
            if (material.HasProperty("_WorkflowMode"))
                material.SetFloat("_WorkflowMode", 1f);
            pbrFinishCache[cacheKey] = material;
            return material;
        }

        private static (string color, string normal, string packed) PbrTexturePaths(
            string resourceFolder, string stem, bool marksmanFinish)
        {
            string colorStem = marksmanFinish ? "DMR_Finish" : stem;
            return (resourceFolder + "/" + colorStem + "_Base_Color",
                resourceFolder + "/" + stem + "_Normal",
                resourceFolder + "/" + stem + "_MetallicSmoothness");
        }

        private static Material AuthoredPbrFinish(AarisWeaponSpec spec, Material source)
        {
            var part = PbrPart(spec, source);
            return part.stem == null ? null :
                CreatePbrFinish(part.label, part.folder, part.stem, part.marksman);
        }

        // The flight loader and the actual renderer must agree on all material
        // variants, including the DMR's shared normal and packed texture.
        private static (string label, string folder, string stem, bool marksman) PbrPart(
            AarisWeaponSpec spec, Material source, bool secondary = false)
        {
            if (spec == null || string.IsNullOrEmpty(spec.modelResource)) return default;
            switch (spec.modelResource)
            {
                case "AarisWeapons/PBR/M4A1/M4A1" when !secondary:
                    return ("M4A1", "AarisWeapons/PBR/M4A1", "M4A1", false);
                case "AarisWeapons/PBR/GreaseGun/Grease_Gun" when !secondary:
                    return ("GreaseGun", "AarisWeapons/PBR/GreaseGun", "Grease_Gun", false);
                case "AarisWeapons/PBR/Shotgun/Shotgun" when !secondary:
                    return ("Shotgun", "AarisWeapons/PBR/Shotgun", "Shotgun", false);
                case "AarisWeapons/PBR/BattleRifle/BattleRifle":
                {
                    string sourceName = source != null ? source.name : string.Empty;
                    bool drum = secondary || sourceName.IndexOf("Drum",
                        System.StringComparison.OrdinalIgnoreCase) >= 0;
                    bool marksman = !drum && spec.id == "DMR";
                    return (drum ? "BattleRifle Drum" :
                            marksman ? "DMR Cold Gunmetal" : "BattleRifle Finish",
                        "AarisWeapons/PBR/BattleRifle",
                        drum ? "BattleRifle_Drum" : "BattleRifle_Finish", marksman);
                }
                case "AarisWeapons/PBR/Sniper/Sniper":
                {
                    string sourceName = source != null ? source.name : string.Empty;
                    bool optic = secondary || sourceName.IndexOf("Optic",
                        System.StringComparison.OrdinalIgnoreCase) >= 0;
                    return (optic ? "Sniper Optic" : "Sniper Finish",
                        "AarisWeapons/PBR/Sniper",
                        optic ? "Sniper_Optic" : "Sniper_Finish", false);
                }
                default:
                    return default;
            }
        }

        private static HashSet<string> PendingWeaponTextures()
        {
            var paths = new HashSet<string>();
            foreach (var spec in AarisWeaponCatalog.LoadedSpecs)
            {
                for (int i = 0; i < 2; i++)
                {
                    var part = PbrPart(spec, null, secondary: i == 1);
                    if (part.stem == null ||
                        (pbrFinishCache.TryGetValue((part.folder, part.stem, part.marksman),
                            out var finish) && finish != null)) continue;
                    var maps = PbrTexturePaths(part.folder, part.stem, part.marksman);
                    paths.Add(maps.color);
                    paths.Add(maps.normal);
                    paths.Add(maps.packed);
                }
            }
            return paths;
        }

        private static Material WeaponFinish(AarisWeaponSpec spec)
        {
            string category = spec != null && spec.category != null
                ? spec.category.ToUpperInvariant() : "";
            string weaponId = spec != null && spec.id != null
                ? spec.id.ToUpperInvariant() : "";
            if (category.Contains("SMG"))
                return CreateWeaponFinish(ref smgFinish, "SMG",
                    new Color(.095f, .11f, .12f), .46f, .31f);
            if (category.Contains("SNIP"))
                return CreateWeaponFinish(ref sniperFinish, "Sniper",
                    new Color(.085f, .105f, .115f), .52f, .28f);
            if (category.Contains("SHOT"))
                return CreateWeaponFinish(ref shotgunFinish, "Shotgun",
                    new Color(.13f, .125f, .115f), .48f, .25f);
            if (weaponId.Contains("BATTLE"))
                return CreateWeaponFinish(ref battleFinish, "BattleRifle",
                    new Color(.12f, .125f, .12f), .58f, .27f);
            return CreateWeaponFinish(ref assaultFinish, "AssaultRifle",
                new Color(.105f, .115f, .115f), .55f, .29f);
        }

        private static Material ConvertedWeaponFinish(
            AarisWeaponSpec spec, Material source)
        {
            if (source == null) return WeaponFinish(spec);
            if (HasAuthoredTexture(source))
            {
                // Imported textured weapons can use legacy Standard shaders.
                // Preserve any already-correct URP material, and convert
                // others ONCE, with all authored texture maps and UVs intact.
                string shaderName = source.shader != null ?
                    source.shader.name : string.Empty;
                if (shaderName == "Aaris/Mobile Subject Lit" ||
                    shaderName == "Universal Render Pipeline/Lit" ||
                    shaderName == "Universal Render Pipeline/Simple Lit")
                    return source;
                if (weaponFinishCache.TryGetValue(source, out Material textured) &&
                    textured != null) return textured;
                Shader urp = AarisShaderCache.Find("Universal Render Pipeline/Lit");
                if (urp == null) return source;
                var converted = new Material(urp)
                {
                    name = "AarisWeaponTexturedURP_" + source.name,
                    enableInstancing = true
                };
                string texProperty = source.HasProperty("_BaseMap") &&
                    source.GetTexture("_BaseMap") != null ?
                    "_BaseMap" : "_MainTex";
                Texture diffuse = source.HasProperty(texProperty) ?
                    source.GetTexture(texProperty) : source.mainTexture;
                if (diffuse != null && converted.HasProperty("_BaseMap"))
                {
                    converted.SetTexture("_BaseMap", diffuse);
                    if (source.HasProperty(texProperty))
                    {
                        converted.SetTextureScale("_BaseMap",
                            source.GetTextureScale(texProperty));
                        converted.SetTextureOffset("_BaseMap",
                            source.GetTextureOffset(texProperty));
                    }
                }
                Color tint = source.HasProperty("_BaseColor") ?
                    source.GetColor("_BaseColor") :
                    source.HasProperty("_Color") ? source.GetColor("_Color") :
                    Color.white;
                converted.SetColor("_BaseColor", tint);
                if (source.HasProperty("_BumpMap") &&
                    source.GetTexture("_BumpMap") != null)
                {
                    converted.SetTexture("_BumpMap", source.GetTexture("_BumpMap"));
                    if (source.HasProperty("_BumpScale") &&
                        converted.HasProperty("_BumpScale"))
                        converted.SetFloat("_BumpScale", Mathf.Clamp(
                            source.GetFloat("_BumpScale"), .2f, 1.5f));
                    converted.EnableKeyword("_NORMALMAP");
                }
                // If legacy art has baked cavity shading, retain it instead
                // of turning concave bodywork into shiny flat-looking metal.
                // No new texture is created; this is a one-time shared
                // conversion used by both held and floor loot visuals.
                if (source.HasProperty("_OcclusionMap") &&
                    source.GetTexture("_OcclusionMap") != null &&
                    converted.HasProperty("_OcclusionMap"))
                {
                    converted.SetTexture("_OcclusionMap",
                        source.GetTexture("_OcclusionMap"));
                    converted.EnableKeyword("_OCCLUSIONMAP");
                    if (source.HasProperty("_OcclusionStrength") &&
                        converted.HasProperty("_OcclusionStrength"))
                        converted.SetFloat("_OcclusionStrength", Mathf.Clamp01(
                            source.GetFloat("_OcclusionStrength")));
                }
                if (source.HasProperty("_MetallicGlossMap") &&
                    source.GetTexture("_MetallicGlossMap") != null)
                {
                    converted.SetTexture("_MetallicGlossMap",
                        source.GetTexture("_MetallicGlossMap"));
                    converted.EnableKeyword("_METALLICSPECGLOSSMAP");
                }
                converted.SetFloat("_Metallic", source.HasProperty("_Metallic")
                    ? Mathf.Clamp01(source.GetFloat("_Metallic")) : .18f);
                converted.SetFloat("_Smoothness", source.HasProperty("_Smoothness")
                    ? Mathf.Clamp01(source.GetFloat("_Smoothness")) :
                    source.HasProperty("_Glossiness") ?
                    Mathf.Clamp01(source.GetFloat("_Glossiness")) : .34f);
                weaponFinishCache[source] = converted;
                return converted;
            }
            if (weaponFinishCache.TryGetValue(source, out Material cached) &&
                cached != null) return cached;

            Material fallback = WeaponFinish(spec);
            Shader shader = AarisShaderCache.Find("Aaris/Mobile Subject Lit");
            if (shader == null || !shader.isSupported)
                shader = AarisShaderCache.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader =
                AarisShaderCache.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) return fallback;

            Color authored = Color.white;
            if (source.HasProperty("_BaseColor"))
                authored = source.GetColor("_BaseColor");
            else if (source.HasProperty("_Color"))
                authored = source.GetColor("_Color");
            float spread = Mathf.Max(authored.r, Mathf.Max(authored.g, authored.b)) -
                Mathf.Min(authored.r, Mathf.Min(authored.g, authored.b));
            float brightness = Mathf.Max(authored.r,
                Mathf.Max(authored.g, authored.b));
            Color baseColor = (spread > .025f || brightness < .82f)
                ? authored : fallback != null && fallback.HasProperty("_BaseColor")
                    ? fallback.GetColor("_BaseColor") : new Color(.11f,.12f,.12f,1f);

            string label = source.name.ToLowerInvariant();
            bool polymer = label.Contains("grip") || label.Contains("stock") ||
                label.Contains("poly") || label.Contains("rubber") ||
                label.Contains("plastic") || label.Contains("brown") ||
                label.Contains("wood") || label.Contains("bole");
            bool optic = label.Contains("scope") || label.Contains("glass") ||
                label.Contains("lens");
            bool metal = label.Contains("metal") || label.Contains("barrel") ||
                label.Contains("receiver") || label.Contains("rail") ||
                label.Contains("bolt") || label.Contains("trigger");
            float metallic = polymer ? .03f : optic ? .12f : metal ? .68f : .42f;
            float smoothness = polymer ? .20f : optic ? .60f : metal ? .43f : .29f;

            var result = new Material(shader)
            {
                name = "AarisWeaponSlot_" + source.name,
                enableInstancing = true
            };
            if (shader.name == "Aaris/Mobile Subject Lit")
                result.EnableKeyword("_AARIS_WEAPON_FINISH");
            if (result.HasProperty("_BaseColor"))
                result.SetColor("_BaseColor", baseColor);
            else result.color = baseColor;
            if (result.HasProperty("_Metallic"))
                result.SetFloat("_Metallic", metallic);
            if (result.HasProperty("_Smoothness"))
                result.SetFloat("_Smoothness", smoothness);
            weaponFinishCache[source] = result;
            return result;
        }

        // The CC0 M4A1 source is authored with barrel along local -Z
        // (native import audit: Barrel z=-32.25, Stock z=+21.52), while all
        // gameplay grip/muzzle math deliberately uses logical +Z. Correct only
        // the imported visual child so IK, muzzle and support-rail axes remain
        // stable for every weapon.
        internal static Quaternion ImportedModelRotation(AarisWeaponSpec spec)
        {
            bool reverseForward = spec != null &&
                (spec.modelResource == "AarisWeapons/PBR/M4A1/M4A1" ||
                 spec.modelResource == "AarisWeapons/PBR/GreaseGun/Grease_Gun" ||
                 spec.modelResource == "AarisWeapons/PBR/Shotgun/Shotgun" ||
                 spec.modelResource == "AarisWeapons/PBR/BattleRifle/BattleRifle" ||
                 spec.modelResource == "AarisWeapons/PBR/Sniper/Sniper");
            return reverseForward
                ? Quaternion.Euler(0f, 180f, 0f)
                : Quaternion.identity;
        }

        internal static void ApplyTextureAwareWeaponFinish(AarisWeaponSpec spec,
            Renderer[] renderers)
        {
            if (renderers == null || renderers.Length == 0) return;
            // One leased list for the entire model. Unity copies the slots
            // on assignment, so the lease can end before any gameplay callback.
            using var lease = ListPool<Material>.Get(out var source);
            foreach (Renderer renderer in renderers)
            {
                // Persistent attachments already share their authored palette.
                // Preserve it instead of converting it to the firearm's atlas.
                if (renderer == null ||
                    renderer.GetComponent<AarisWeaponAttachmentVisual>() != null) continue;
                renderer.GetSharedMaterials(source);
                bool changed = false;
                for (int i = 0; i < source.Count; i++)
                {
                    Material finish = AuthoredPbrFinish(spec, source[i]) ??
                        ConvertedWeaponFinish(spec, source[i]);
                    if (finish == null) continue;
                    if (finish == source[i]) continue;
                    source[i] = finish;
                    changed = true;
                }
                if (changed) renderer.SetSharedMaterials(source);
            }
        }

        private void Awake()
        {
            combat = GetComponent<AarisBattleActions>();
            motor = GetComponent<AarisThirdPersonPlayer>();
            capsule = GetComponent<CharacterController>();
            tacticalHud = GetComponent<AarisOfflineTacticalHUD>();
        }

        public void BindLootWorld(AarisWeaponLootWorld world)
        {
            if (world != lootWorld && preparedEffects != null)
            {
                Destroy(preparedEffects.gameObject);
                preparedEffects = null;
                preparedSteps = 0;
            }
            lootWorld = world;
        }

        private bool FlightEnded(AarisOfflineDrop drop) =>
            !isActiveAndEnabled || HasAnyGun || lootWorld == null || !lootWorld.isActiveAndEnabled || drop == null ||
            !drop.isActiveAndEnabled || drop.HasLanded || (drop.RouteReady && !drop.ShouldDeferGroundLoot);

        private static bool QuietFlightFrame(AarisOfflineDrop drop)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (AarisMobileStreamingFrameGate.LimitViewPrefetch || AarisMobileStreamingFrameGate.LateFrameBusy)
                return false;
#endif
            return drop.RouteReady && AarisWeaponCatalog.Ready && Time.timeScale > 0f &&
                drop.Phase != AarisOfflineDrop.DropPhase.Opening &&
                !AarisMobileStreamingFrameGate.CameraTurning && !AarisMobileStreamingFrameGate.WorldWorkReserved;
        }

        private void PrepareNextEffectsStep()
        {
            if (preparedEffects == null)
            {
                var root = new GameObject("Aaris pending shot effects");
                root.SetActive(false);
                root.transform.SetParent(lootWorld.transform, false);
                root.layer = gameObject.layer;
                preparedEffects = root.AddComponent<AarisEquippedGun>();
                preparedSteps = 0;
            }
            preparedEffects.PrepareEffects(preparedSteps++);
        }

        // No extra weapon mesh or third inventory slot. The loot world owns the
        // inactive effects until pickup, outside the player's flight visibility
        // snapshot. All steps are optional and stop before near-ground streaming.
        private IEnumerator Start()
        {
            var drop = GetComponent<AarisOfflineDrop>();
            if (drop == null || lootWorld == null) yield break;
            const AarisMobileStreamingFrameGate.Work work = AarisMobileStreamingFrameGate.Work.GroundLoot;
            for (int step = 0; step <= AarisEquippedGun.PreparationSteps; step++)
            {
                do
                {
                    yield return null;
                    if (FlightEnded(drop)) yield break;
                }
                while (!QuietFlightFrame(drop) || !AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work));
                using (new AarisMobileStreamingFrameGate.WorkTimer(work))
                {
                    if (step == AarisEquippedGun.PreparationSteps)
                    {
                        var visual = GetComponent<AarisCharacterVisual>();
                        if (visual != null && visual.HasWorkingHumanoid) ResolveHumanoidBones();
                        break;
                    }
                    PrepareNextEffectsStep();
                }
            }

#if UNITY_EDITOR && ENABLE_MONO
            yield return PrepareEditorGroundCode(drop);
#endif
            // Avoid the first synchronous disk read on descent or pickup. The
            // rival, floor and held models use the same authored maps. Request
            // only one at a time, respecting the shared native loader budget.
            do
            {
                yield return null;
                if (FlightEnded(drop)) yield break;
            }
            while (!QuietFlightFrame(drop));
            foreach (string path in PendingWeaponTextures())
            {
                ResourceRequest request;
                do
                {
                    yield return null;
                    if (FlightEnded(drop)) yield break;
                    request = QuietFlightFrame(drop)
                        ? AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Texture2D>(path, work)
                        : null;
                }
                while (request == null);
                yield return request;
            }
#if UNITY_EDITOR && ENABLE_MONO
            // The first streamed car can arrive during descent. Use the same
            // one-method flight budget, after all weapon texture requests.
            var vehicles = AarisVehicleWorld.ActiveWorld;
            if (vehicles != null && vehicles.FreshVehicleBuilds == 0 && !FlightEnded(drop))
            {
                yield return PrepareEditorMethods(drop, new (System.Type type, string[] names)[]
                {
                    (typeof(AarisVehicleWorld), AarisVehicleWorld.FirstBuildMethods),
                    (typeof(AarisVehicleMotor), AarisVehicleMotor.FirstBuildMethods)
                });
            }
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            // Lowest flight priority. A cold Gloo or medkit mesh would cost
            // a second supply scan on landing. Never block the near-ground scan.
            do
            {
                yield return null;
                if (FlightEnded(drop)) yield break;
            }
            while (!QuietFlightFrame(drop) || AarisAndroidThermalGovernor.SuspendSpeculativePrefetch ||
                !AarisSupplyGeometry.PrefetchRoomMeshes());
#endif
        }

#if UNITY_EDITOR && ENABLE_MONO
        // Mono's first call can compile several large IK solvers in a single
        // frame. Compile one per quiet frame without invoking gameplay, moving
        // the skeleton or advancing random state. IL2CPP is already AOT.
        private IEnumerator PrepareEditorGroundCode(AarisOfflineDrop drop)
        {
            return PrepareEditorMethods(drop, new (System.Type type, string[] names)[]
            {
                (typeof(AarisCharacterVisual), AarisCharacterVisual.GroundEntryMethods),
                (typeof(AarisThirdPersonPlayer), AarisThirdPersonPlayer.GroundEntryMethods),
                (typeof(AarisWeaponLootWorld), AarisWeaponLootWorld.GroundEntryMethods),
                (typeof(AarisWeaponPickup), new[] { nameof(AarisWeaponPickup.Initialize) }),
                (typeof(AarisWeaponMeshBounds), new[] { nameof(AarisWeaponMeshBounds.TryMeasure) }),
                (typeof(AarisEquippedGun), new[] { nameof(AarisEquippedGun.Configure) }),
                (typeof(AarisWeaponInventory), new[]
                {
                    nameof(TryInstallPickup), nameof(AttachModelsToSockets), nameof(AlignSupportHand),
                    nameof(ReachArm), nameof(ApplyProceduralWeaponMotion), nameof(ApplyFingerGrip),
                    nameof(AlignSupportWristRotation), nameof(BendDigitTowardGrip), nameof(BendGripJoint),
                    nameof(ReachableSupportGripZ), nameof(FitTriggerGripToArmReach), nameof(CacheBackWeaponFit),
                    nameof(RotatedBackBounds), nameof(SetHierarchyLayer), nameof(ApplyTextureAwareWeaponFinish),
                    nameof(CreatePbrFinish)
                })
            });
        }

        private IEnumerator PrepareEditorMethods(AarisOfflineDrop drop, (System.Type type, string[] names)[] groups)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.DeclaredOnly |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
            foreach (var group in groups)
            {
                foreach (var method in group.type.GetMethods(flags))
                {
                    if (System.Array.IndexOf(group.names, method.Name) < 0) continue;
                    do
                    {
                        yield return null;
                        if (FlightEnded(drop)) yield break;
                    }
                    while (!QuietFlightFrame(drop) || AarisMobileStreamingFrameGate.IsInteractionFrame);
                    try
                    {
                        // Request JIT compilation only. Never retain or call the address.
                        _ = method.MethodHandle.GetFunctionPointer();
                    }
                    catch (System.NotSupportedException) { yield break; }
                }
            }
        }
#endif

        private void OnDestroy()
        {
            if (preparedEffects != null) Destroy(preparedEffects.gameObject);
        }

        internal void BindTacticalHud(AarisOfflineTacticalHUD hud) => tacticalHud = hud;

        // Both touchscreen and keyboard actions share the same on-foot authority.
        // Paused time, suspended combat and vehicle seats must not mutate ammo,
        // stances or floor loot through a still-visible HUD callback.
        private bool HasWeaponAuthority =>
            isActiveAndEnabled && Time.timeScale > 0f &&
            motor != null && motor.isActiveAndEnabled &&
            (combat == null || combat.isActiveAndEnabled);
        private bool AcceptsPlayerWeaponInput =>
            HasWeaponAuthority && !AarisTacticalAwareness.BlocksPlayerInput(transform);
        internal bool CanEditBag => HasWeaponAuthority && AarisTacticalAwareness.IsBagOpen(transform);

        public void RequestPickup()
        {
            if (!AcceptsPlayerWeaponInput) return;
            // One PICK button for an actual nearby bot death crate or floor gun.
            // Never consume both in the same tap.
            if (AarisDeathCrateWorld.TryLootNearest(transform, this)) return;
            if (tacticalHud != null && tacticalHud.TryPickNearbySupply()) return;
            // Keep the same exact on-foot authority on the existing floor path.
            if (AcceptsPlayerWeaponInput && lootWorld != null)
                lootWorld.RequestPickup();
        }

        internal void RequestContextPickup(bool crate, AarisSupplyKind? supply,
            AarisWeaponPickup weapon, int candidateIndex, bool swap)
        {
            if (!AcceptsPlayerWeaponInput) return;
            if (crate)
                AarisDeathCrateWorld.TryLootNearest(transform, this);
            else if (supply.HasValue && tacticalHud != null)
                tacticalHud.TryPickDisplayedSupply(supply.Value);
            else if (weapon != null && lootWorld != null && RequiresExchangeDrop == swap)
                lootWorld.TakeDisplayedPickup(weapon, candidateIndex);
        }

        // No physical query or FBX load during the 0.25s crate hint scan.
        // Two occupied slots need an active floor world to preserve the
        // outgoing weapon before accepting another.
        internal bool CanPickupDeathCrateGun =>
            AcceptsPlayerWeaponInput &&
            (!RequiresExchangeDrop ||
             (lootWorld != null && lootWorld.isActiveAndEnabled));

        // Authored field packs supply the active weapon only. Dropped ammo
        // carries its weapon type and cannot refill an unrelated gun.
        internal bool CanReceiveFieldAmmo(AarisWeaponSpec source) =>
            AcceptsPlayerWeaponInput && HasGun &&
            (source == null || equipped.Spec.id == source.id) && equipped.HasReserveSpace;

        internal int AddFieldAmmo(int rounds, AarisWeaponSpec source = null) =>
            CanReceiveFieldAmmo(source) ? equipped.AddReserve(rounds) : 0;

        internal bool CanReceiveDeathCrateAmmo(AarisWeaponSpec spec)
        {
            if (!AcceptsPlayerWeaponInput || spec == null) return false;
            return (equipped != null && equipped.Spec != null &&
                    equipped.Spec.id == spec.id && equipped.HasReserveSpace) ||
                   (stowed != null && stowed.Spec != null &&
                    stowed.Spec.id == spec.id && stowed.HasReserveSpace);
        }

        internal bool TryPickupDeathCrateGun(AarisWeaponState incoming)
        {
            if (!CanPickupDeathCrateGun || incoming == null) return false;
            if (RequiresExchangeDrop)
                return lootWorld != null && lootWorld.TryExchangeDeathCrateGun(incoming);
            return TryPickup(incoming, out AarisWeaponState displaced) &&
                displaced == null;
        }

        internal int AddDeathCrateAmmo(AarisWeaponSpec spec, int amount)
        {
            if (!AcceptsPlayerWeaponInput || spec == null || amount <= 0) return 0;
            int added = 0;
            // Two slots can carry the same type. Fill any remaining capacity
            // in the back slot when the equipped gun's reserve reaches its cap.
            if (equipped != null && equipped.Spec != null &&
                equipped.Spec.id == spec.id)
                added += equipped.AddReserve(amount);
            if (stowed != null && stowed.Spec != null &&
                stowed.Spec.id == spec.id && added < amount)
                added += stowed.AddReserve(amount - added);
            return added;
        }

        public bool DropCurrent() => AcceptsPlayerWeaponInput &&
            lootWorld != null && lootWorld.TryDropEquipped();

        internal bool DropSlotFromBag(int slot) => CanEditBag &&
            lootWorld != null && lootWorld.TryDropGun(GunInSlot(slot));

        internal bool SelectSlot(int slot)
        {
            if (!AcceptsPlayerWeaponInput) return false;
            AarisEquippedGun selected = GunInSlot(slot);
            if (selected == null) return false;
            if (selected == stowed) return SwapWeapons();
            return !fistMode || ToggleFists();
        }

        internal bool SelectFists() => HasGun && ToggleFists();

        private static void SetHierarchyLayer(GameObject root, int layer)
        {
            if (root == null) return;
            using var lease = ListPool<Transform>.Get(out var nodes);
            root.GetComponentsInChildren<Transform>(true, nodes);
            foreach (Transform node in nodes)
                node.gameObject.layer = layer;
        }

        /// <summary>
        /// An atomic exchange. Preload the incoming FBX before detaching the
        /// existing gun. The previous gun is returned as a complete state
        /// snapshot so the world can leave it on the ground.
        /// </summary>
        public bool TryPickup(AarisWeaponState incoming, out AarisWeaponState dropped) =>
            TryInstallPickup(incoming, false, out dropped);

        internal bool TryAutoPickup(AarisWeaponState incoming) =>
            AcceptsPlayerWeaponInput && !RequiresExchangeDrop &&
            TryInstallPickup(incoming, true, out _);

        internal bool TryEquipFloorWeapon(AarisWeaponPickup pickup, bool automatic, out AarisWeaponState dropped)
        {
            dropped = null;
            if (pickup == null || !AcceptsPlayerWeaponInput || (automatic && RequiresExchangeDrop)) return false;
            return TryInstallPickup(pickup.State, automatic, out dropped, pickup);
        }

        private bool TryFitCatalogModel(AarisWeaponState incoming, GameObject root, GameObject prefab,
            AarisEquippedGun prepared,
            out Transform mesh, out Bounds combinedBounds, out Bounds visualBounds)
        {
            var visible = Instantiate(prefab, root.transform);
            mesh = visible.transform;
            if (prepared != null) visible.transform.SetAsFirstSibling();
            SetHierarchyLayer(root, gameObject.layer);
            var renderers = visible.GetComponentsInChildren<Renderer>(true);
            AarisWeaponPickup.DisableImportedColliders(visible);
            ApplyTextureAwareWeaponFinish(incoming.Spec, renderers);
            mesh.localPosition = Vector3.zero;
            mesh.localRotation = ImportedModelRotation(incoming.Spec);
            // World-space Renderer.bounds can be stale immediately after
            // scaling. Measure the same root-local mesh corners on both paths.
            return AarisWeaponMeshBounds.TryMeasure(root.transform,
                renderers, out combinedBounds, out visualBounds);
        }

        private bool TryInstallPickup(AarisWeaponState incoming, bool fillSpare, out AarisWeaponState dropped,
            AarisWeaponPickup floor = null)
        {
            dropped = null;
            if (incoming == null || incoming.Spec == null || !incoming.Spec.Valid)
                return false;
            // Only a full-slot replacement can reuse the held model. Filling
            // the spare slot must keep two independent weapons and ammo states.
            // Exact catalog identity also preserves the fitted meshes, optic,
            // materials and hand/back bounds; equal IDs alone are insufficient.
            if (!fillSpare && equipped != null && stowed != null &&
                weaponRoot != null && weaponRoot == equipped.transform &&
                equipped.TryReplaceMatchingState(incoming, out dropped))
            {
                ResetCombatTransition();
                equipped.enabled = true;
                fistMode = false;
                if (combat != null) combat.Equip(equipped);
                AttachModelsToSockets();
                if (Debug.isDebugBuild)
                    Debug.Log("Aaris: equipped " + equipped.DisplayName +
                        " (replaced hand gun dropped)");
                return true;
            }
            // A visible floor pickup already owns a fitted and finished FBX.
            // Keep that hierarchy on the floor until configuration succeeds.
            // The immediate starter, crates and invalidated models still use
            // the catalog path. Ammo always comes from the immutable record.
            Bounds combinedBounds = default, visualBounds = default;
            bool transfer = floor != null && floor.TryMeasureForHand(incoming, out combinedBounds, out visualBounds);
            GameObject prefab = transfer ? null : AarisWeaponCatalog.ModelFor(incoming.Spec);
            if (!transfer && prefab == null) return false;

            // A flight may end before any or all preparation steps run.
            // Configure completes missing effects synchronously. Never make a
            // pickup wait for a speculative job or commit ahead of validation.
            var prepared = preparedEffects;
            preparedEffects = null;
            preparedSteps = 0;
            nextEffectsStep = Time.unscaledTime + .25f;
            var root = prepared != null ? prepared.gameObject : new GameObject();
            root.name = "Aaris Equipped " + incoming.Spec.id;
            root.layer = gameObject.layer;
            root.transform.SetParent(transform, false);
            if (prepared != null) root.SetActive(true);
            Transform mesh = null;
            if (!transfer && !TryFitCatalogModel(incoming, root, prefab, prepared,
                    out mesh, out combinedBounds, out visualBounds))
            {
                Destroy(root);
                Debug.LogError("Aaris: weapon has invalid mesh geometry: " +
                    incoming.Spec.id);
                return false;
            }
            float longest = Mathf.Max(combinedBounds.size.x,
                Mathf.Max(combinedBounds.size.y, combinedBounds.size.z));
            float scale = Mathf.Clamp(
                incoming.Spec.presentationLengthMetres / longest,
                0.0000001f, 10f) * incoming.Spec.handScale;
            // Keep the entire gun body centered a short distance forward
            // from the animated right wrist, regardless of imported FBX pivot.
            // Keep the receiver/trigger near the grip for all five real-size FBXs.
            Vector3 bodyCenter = new Vector3(0f, -0.025f,
                incoming.Spec.presentationLengthMetres * 0.22f);
            Vector3 offset = bodyCenter - combinedBounds.center * scale;
            if (!transfer)
            {
                mesh.localScale *= scale;
                mesh.localPosition = offset;
            }

            var next = prepared != null ? prepared : root.AddComponent<AarisEquippedGun>();
            next.Configure(incoming);
            if (!next.Configured)
            {
                Destroy(root);
                return false;
            }
            if (transfer)
            {
                mesh = floor.TransferModelTo(root.transform, scale, offset);
                SetHierarchyLayer(root, gameObject.layer);
            }
            // Scale and translate the measured envelopes together. Optics
            // only enlarge the visual sling envelope and keep the stock anchor.
            var bodyBounds = new Bounds(bodyCenter, combinedBounds.size * scale);
            var slingBounds = new Bounds(mesh.localPosition + visualBounds.center * scale,
                visualBounds.size * scale);
            CacheBackWeaponFit(root.transform, slingBounds, bodyBounds, mesh);

            // Automatic pickup into a spare slot preserves the current draw,
            // camera aim, reload and physical slot positions.
            if (fillSpare && equipped != null)
            {
                stowed = next;
                stowedRoot = root.transform;
                stowed.enabled = false;
                AttachModelsToSockets();
                return true;
            }

            // Commit only after the new visible FBX and weapon state are valid.
            // First replacement fills the spare/back slot without losing ammo.
            // A full inventory retains its spare and drops just the old hand gun.
            bool full = equipped != null && stowed != null;
            dropped = full ? equipped.CaptureState() : null;
            Transform removedRoot = full ? weaponRoot : null;
            if (!full && equipped != null)
            {
                stowed = equipped;
                stowedRoot = weaponRoot;
                stowed.enabled = false; // Stowed reload resolves when drawn.
                equippedSlot = 1 - equippedSlot;
            }
            ResetCombatTransition();
            equipped = next;
            weaponRoot = root.transform;
            equipped.enabled = true;
            fistMode = false;
            if (combat != null) combat.Equip(equipped);
            AttachModelsToSockets();
            if (!transfer || !TryKeepShotEffects(removedRoot))
                DestroyGunRoot(removedRoot);
            if (Debug.isDebugBuild)
                Debug.Log("Aaris: equipped " + next.DisplayName +
                    (dropped != null ? " (replaced hand gun dropped)" :
                     stowed != null ? " (previous gun on back)" : ""));
            return true;
        }

        /// <summary>
        /// Called only after the world validates a physical floor and
        /// reserves a drop pickup. Cannot lose a gun on invalid terrain.
        /// </summary>
        public bool TryRemove(out AarisWeaponState removed) => TryRemoveGun(equipped, out removed);

        internal bool TryRemoveGun(AarisEquippedGun gun, out AarisWeaponState removed)
        {
            removed = null;
            if (gun == null || (gun != equipped && gun != stowed)) return false;
            removed = gun.CaptureState();
            if (removed == null) return false;
            if (gun == stowed)
            {
                Transform discardedBack = stowedRoot;
                stowed = null;
                stowedRoot = null;
                DestroyGunRoot(discardedBack);
                AttachModelsToSockets();
                return true;
            }

            ResetCombatTransition();
            Transform discarded = weaponRoot;
            equipped = stowed;
            weaponRoot = stowedRoot;
            equippedSlot = equipped != null ? 1 - equippedSlot : 0;
            stowed = null;
            stowedRoot = null;
            fistMode = false;
            if (equipped != null) equipped.enabled = true;
            if (combat != null) combat.Equip(equipped);
            DestroyGunRoot(discarded);
            AttachModelsToSockets();
            return true;
        }

        // The dropped gun already has an independent immutable world record.
        // Keep at most one inactive set of effects, never its FBX, slot or
        // ammunition. Direct drops and failed transactions use normal cleanup.
        private bool TryKeepShotEffects(Transform discarded)
        {
            if (discarded == null || discarded == weaponRoot || discarded == stowedRoot ||
                preparedEffects != null || lootWorld == null || !lootWorld.isActiveAndEnabled ||
                !backWeaponFits.TryGetValue(discarded, out BackWeaponFit fit) ||
                fit.model == null || fit.model.parent != discarded ||
                !discarded.TryGetComponent(out AarisEquippedGun spent))
                return false;
            backWeaponFits.Remove(discarded);
            discarded.gameObject.SetActive(false);
            // Destroy is deferred. A second transaction in this very frame
            // must be able to activate the effects without the outgoing mesh.
            fit.model.gameObject.SetActive(false);
            fit.model.SetParent(null, false);
            Destroy(fit.model.gameObject);
            spent.RetireForReuse();
            discarded.SetParent(lootWorld.transform, false);
            discarded.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            discarded.localScale = Vector3.one;
            discarded.name = "Aaris pending shot effects";
            spent.enabled = true;
            preparedEffects = spent;
            preparedSteps = AarisEquippedGun.PreparationSteps;
            return true;
        }

        private void DestroyGunRoot(Transform discarded)
        {
            if (discarded == null) return;
            backWeaponFits.Remove(discarded);
            discarded.gameObject.SetActive(false);
            Destroy(discarded.gameObject);
        }

        public bool Reload()
        {
            if (!AcceptsPlayerWeaponInput || !HasGun || !equipped.BeginReload()) return false;
            if (tacticalHud != null) tacticalHud.CancelForWeaponAction();
            return true;
        }

        /// <summary>Unarmed punching without deleting either carried FBX.</summary>
        public bool ToggleFists()
        {
            if (!AcceptsPlayerWeaponInput || equipped == null) return false;
            ResetCombatTransition();
            fistMode = !fistMode;
            equipped.enabled = !fistMode;
            if (combat != null) combat.Equip(fistMode ? null : equipped);
            AttachModelsToSockets();
            return true;
        }

        /// <summary>Swap hand and back slots; preserve reload/ammo exactly.</summary>
        public bool SwapWeapons()
        {
            if (!AcceptsPlayerWeaponInput || stowed == null || equipped == null)
                return false;
            ResetCombatTransition();
            AarisEquippedGun oldGun = equipped;
            equipped = stowed;
            stowed = oldGun;
            Transform oldRoot = weaponRoot;
            weaponRoot = stowedRoot;
            stowedRoot = oldRoot;
            equippedSlot = 1 - equippedSlot;
            fistMode = false;
            equipped.enabled = true;
            stowed.enabled = false;
            equipped.RefreshReload();
            if (combat != null) combat.Equip(equipped);
            AttachModelsToSockets();
            return true;
        }

        public void ToggleAim()
        {
            if (!AcceptsPlayerWeaponInput) return;
            bool nextAim = !aiming && HasGun;
            if (nextAim == aiming) return;
            aiming = nextAim;
            if (tacticalHud != null) tacticalHud.CancelForWeaponAction();
            if (aiming && motor != null) motor.CancelAutoSprint();
            if (motor != null)
                motor.SetWeaponAimFov(aiming ? motor.WeaponAimFov(equipped.Spec) : -1f);
        }

        public void InterruptForTacticalAction()
        {
            if (!AcceptsPlayerWeaponInput) return;
            if (tacticalHud != null) tacticalHud.CancelHealingForAction();
            SetSupplySling(null);
            if (combat != null) combat.InterruptForTacticalAction();
            CancelAim();
            ResetWeaponPresentation();
            if (equipped != null) equipped.CancelReload();
        }

        private void ResetCombatTransition()
        {
            if (tacticalHud != null) tacticalHud.CancelForWeaponAction();
            SetSupplySling(null);
            if (combat != null) combat.SetFireHeld(false);
            CancelAim();
            ResetWeaponPresentation();
        }

        internal void CancelAim()
        {
            aiming = false;
            if (motor != null) motor.SetWeaponAimFov(-1f);
        }

        private void ResetWeaponPresentation()
        {
            weaponMotionReady = false;
            smoothedWeaponSway = Vector3.zero;
            visualRecoilDegrees = visualRecoilVelocity = 0f;
            visualKickback = visualKickbackVelocity = 0f;
            if (motor != null) motor.ResetWeaponPresentation();
            AarisCombatFeedbackHUD.ResetWeaponPresentation(gameObject);
        }

        internal void NotifyAcceptedShot(AarisEquippedGun gun, float stanceMultiplier)
        {
            if (!AcceptsPlayerWeaponInput || !HasGun || gun != equipped) return;
            AarisCombatFeel.Profile feel = gun.CombatFeel;
            AdvanceViewRecovery(Mathf.Clamp(Time.deltaTime, 0f, .15f), feel.viewRecovery);
            float stability = Mathf.Clamp(stanceMultiplier, .4f, 1f);
            visualRecoilDegrees = Mathf.Min(6f,
                visualRecoilDegrees + feel.viewKickDegrees * stability);
            visualKickback = Mathf.Min(.075f,
                visualKickback + feel.viewKickMetres * stability);
            visualRecoilVelocity = Mathf.Max(0f, visualRecoilVelocity);
            visualKickbackVelocity = Mathf.Max(0f, visualKickbackVelocity);
        }

        private void AdvanceViewRecovery(float dt, float recovery)
        {
            int frame = Time.frameCount;
            if (viewStepFrame == frame || dt <= 0f) return;
            viewStepFrame = frame;
            if (visualRecoilDegrees == 0f && visualRecoilVelocity == 0f &&
                visualKickback == 0f && visualKickbackVelocity == 0f) return;
            AarisCombatFeel.StepSpring(ref visualRecoilDegrees,
                ref visualRecoilVelocity, recovery, dt);
            AarisCombatFeel.StepSpring(ref visualKickback,
                ref visualKickbackVelocity, recovery, dt);
        }

        private void FindHumanoidSockets()
        {
            ResolveHumanoidBones();
            // Cache transforms in flight, but calibrate in the actual first
            // equipped pose. The parachute rotates the torso independently.
            if (chest != null && chest != calibratedChest)
            {
                calibratedChest = chest;
                chestToRootRestRotation = Quaternion.Inverse(chest.rotation) *
                    transform.rotation;
            }
        }

        private void ResolveHumanoidBones()
        {
            if (hand != null && chest != null && leftUpperArm != null &&
                leftForearm != null && leftHand != null &&
                rightUpperArm != null && rightForearm != null &&
                fingerRigResolved) return;
            if (Time.unscaledTime < nextRigSearch) return;
            nextRigSearch = Time.unscaledTime + 1f;
            foreach (var animator in GetComponentsInChildren<Animator>(true))
            {
                if (animator == null || animator.avatar == null ||
                    !animator.avatar.isValid || !animator.avatar.isHuman) continue;
                hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
                chest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
                if (chest == null) chest = animator.GetBoneTransform(HumanBodyBones.Chest);
                if (chest == null) chest = animator.GetBoneTransform(HumanBodyBones.Spine);
                holsterHips = animator.GetBoneTransform(HumanBodyBones.Hips);
                holsterNeck = animator.GetBoneTransform(HumanBodyBones.Neck);
                leftUpperArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                leftForearm = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
                leftThumb = animator.GetBoneTransform(HumanBodyBones.LeftThumbProximal);
                leftMiddle = animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
                rightUpperArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
                rightForearm = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                rightThumb = animator.GetBoneTransform(HumanBodyBones.RightThumbProximal);
                rightGripDigits[0] = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
                rightGripDigits[1] = animator.GetBoneTransform(HumanBodyBones.RightIndexIntermediate);
                rightGripDigits[2] = animator.GetBoneTransform(HumanBodyBones.RightIndexDistal);
                rightGripDigits[3] = animator.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
                rightGripDigits[4] = animator.GetBoneTransform(HumanBodyBones.RightMiddleIntermediate);
                rightGripDigits[5] = animator.GetBoneTransform(HumanBodyBones.RightMiddleDistal);
                rightGripDigits[6] = animator.GetBoneTransform(HumanBodyBones.RightRingProximal);
                rightGripDigits[7] = animator.GetBoneTransform(HumanBodyBones.RightRingIntermediate);
                rightGripDigits[8] = animator.GetBoneTransform(HumanBodyBones.RightRingDistal);
                rightGripDigits[9] = animator.GetBoneTransform(HumanBodyBones.RightLittleProximal);
                rightGripDigits[10] = animator.GetBoneTransform(HumanBodyBones.RightLittleIntermediate);
                rightGripDigits[11] = animator.GetBoneTransform(HumanBodyBones.RightLittleDistal);
                leftGripDigits[0] = animator.GetBoneTransform(HumanBodyBones.LeftIndexProximal);
                leftGripDigits[1] = animator.GetBoneTransform(HumanBodyBones.LeftIndexIntermediate);
                leftGripDigits[2] = animator.GetBoneTransform(HumanBodyBones.LeftIndexDistal);
                leftGripDigits[3] = animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
                leftGripDigits[4] = animator.GetBoneTransform(HumanBodyBones.LeftMiddleIntermediate);
                leftGripDigits[5] = animator.GetBoneTransform(HumanBodyBones.LeftMiddleDistal);
                leftGripDigits[6] = animator.GetBoneTransform(HumanBodyBones.LeftRingProximal);
                leftGripDigits[7] = animator.GetBoneTransform(HumanBodyBones.LeftRingIntermediate);
                leftGripDigits[8] = animator.GetBoneTransform(HumanBodyBones.LeftRingDistal);
                leftGripDigits[9] = animator.GetBoneTransform(HumanBodyBones.LeftLittleProximal);
                leftGripDigits[10] = animator.GetBoneTransform(HumanBodyBones.LeftLittleIntermediate);
                leftGripDigits[11] = animator.GetBoneTransform(HumanBodyBones.LeftLittleDistal);
                fingerRigResolved = true;
                if (hand != null) break;
            }
        }

        // Barrel +Z and the rifle's broad side both lie in the back plane.
        // Using Vector3.back as LookRotation's up vector instead rolled the
        // magazine/receiver height directly through the coat and away from it.
        private static readonly Quaternion RightSling = Quaternion.LookRotation(
            new Vector3(-.40f, -.9165151f, 0f),
            new Vector3(.9165151f, -.40f, 0f));
        private static readonly Quaternion LeftSling = Quaternion.LookRotation(
            new Vector3(.40f, -.9165151f, 0f),
            new Vector3(-.9165151f, -.40f, 0f));

        private static Bounds RotatedBackBounds(Bounds source, Quaternion rotation)
        {
            Vector3 e = source.extents;
            Vector3 x = rotation * new Vector3(e.x, 0f, 0f);
            Vector3 y = rotation * new Vector3(0f, e.y, 0f);
            Vector3 z = rotation * new Vector3(0f, 0f, e.z);
            Vector3 rotatedExtents = new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
            return new Bounds(rotation * source.center, rotatedExtents * 2f);
        }

        private void CacheBackWeaponFit(Transform item, Bounds visualBounds,
            Bounds bodyBounds, Transform model = null)
        {
            Vector3 stockPoint = bodyBounds.center +
                Vector3.back * bodyBounds.extents.z;
            Vector3 stockFromVisualCentre = stockPoint - visualBounds.center;
            backWeaponFits[item] = new BackWeaponFit
            {
                right = RotatedBackBounds(visualBounds, RightSling),
                left = RotatedBackBounds(visualBounds, LeftSling),
                // PlaceOnBack subtracts the visual envelope centre. Express the
                // original body stock point relative to that same centre so an
                // optic cannot shift the stock's shoulder anchor.
                rightStockX = (RightSling * stockFromVisualCentre).x,
                leftStockX = (LeftSling * stockFromVisualCentre).x,
                model = model,
                modelPosition = model != null ? model.localPosition : Vector3.zero,
                modelRotation = model != null ? model.localRotation : Quaternion.identity
            };
        }

        private Quaternion AnimatedBackBasis()
        {
            // Bone positions resolve the imported FBX axes and the current
            // crouch/run bend directly. A first lookup made mid-crouch must
            // not become a permanently tilted "rest" rotation for this socket.
            if (holsterHips != null && holsterNeck != null &&
                leftUpperArm != null && rightUpperArm != null)
            {
                Vector3 across = rightUpperArm.position - leftUpperArm.position;
                Vector3 up = holsterNeck.position - holsterHips.position;
                Vector3 forward = Vector3.Cross(across, up);
                if (forward.sqrMagnitude > .0001f && up.sqrMagnitude > .0001f)
                    return Quaternion.LookRotation(forward.normalized, up.normalized);
            }
            return chest != null && chest == calibratedChest
                ? chest.rotation * chestToRootRestRotation : transform.rotation;
        }

        internal void RegisterBackGarmentSurface(Transform[] garmentBones,
            Vector3[] worldPoints, BoneWeight[] weights, int low, int high, int right, int left)
        {
            // Called once by the real tailored mesh at construction. These are
            // its authored surface vertices and exact skin weights, not a body
            // radius guessed from a differently positioned UpperChest pivot.
            if (garmentBones == null || worldPoints == null || weights == null ||
                worldPoints.Length < 9 || worldPoints.Length > 64 || weights.Length != worldPoints.Length ||
                low < 0 || high < 0 || right < 0 || left < 0 ||
                low >= weights.Length || high >= weights.Length ||
                right >= weights.Length || left >= weights.Length) return;
            int maximumBone = -1;
            for (int i = 0; i < weights.Length; i++)
            {
                BoneWeight w = weights[i];
                for (int slot = 0; slot < 4; slot++)
                {
                    float share = slot == 0 ? w.weight0 : slot == 1 ? w.weight1 : slot == 2 ? w.weight2 : w.weight3;
                    if (share <= 0f) continue;
                    int id = slot == 0 ? w.boneIndex0 : slot == 1 ? w.boneIndex1 : slot == 2 ? w.boneIndex2 : w.boneIndex3;
                    if (id < 0 || id >= garmentBones.Length || garmentBones[id] == null) return;
                    maximumBone = Mathf.Max(maximumBone, id);
                }
            }
            if (maximumBone < 0 || maximumBone > 3) return; // torso only, never tails/limbs
            var samples = new BackSurfaceSample[weights.Length];
            for (int i = 0; i < weights.Length; i++)
            {
                BoneWeight w = weights[i]; Vector3 p = worldPoints[i];
                samples[i] = new BackSurfaceSample {
                    weights = w,
                    local0 = w.weight0 > 0f ? garmentBones[w.boneIndex0].InverseTransformPoint(p) : Vector3.zero,
                    local1 = w.weight1 > 0f ? garmentBones[w.boneIndex1].InverseTransformPoint(p) : Vector3.zero,
                    local2 = w.weight2 > 0f ? garmentBones[w.boneIndex2].InverseTransformPoint(p) : Vector3.zero,
                    local3 = w.weight3 > 0f ? garmentBones[w.boneIndex3].InverseTransformPoint(p) : Vector3.zero
                };
            }
            backSurfaceBones = new Transform[maximumBone + 1];
            for (int i = 0; i < backSurfaceBones.Length; i++) backSurfaceBones[i] = garmentBones[i];
            backSurfaceMatrices = new Matrix4x4[backSurfaceBones.Length];
            backSurfaceSamples = samples;
            backSurfaceWorld = new Vector3[samples.Length];
            backSurfaceLow = low; backSurfaceHigh = high;
            backSurfaceRight = right; backSurfaceLeft = left;
            backSurfaceFrame = -1; backSurfaceFrameValid = false;
#if UNITY_EDITOR
            Debug.Log("HERO_HOLSTER registered surfaceSamples=" + samples.Length +
                " animatedBones=" + backSurfaceBones.Length, this);
#endif
        }

        private bool TryBackGarmentFrame(out Vector3 origin, out Quaternion rotation, out float plane)
        {
            origin = backSurfaceOrigin; rotation = backSurfaceRotation; plane = backSurfacePlane;
            if (backSurfaceSamples == null || backSurfaceBones == null) return false;
            if (backSurfaceFrame == Time.frameCount) return backSurfaceFrameValid;
            backSurfaceFrame = Time.frameCount; backSurfaceFrameValid = false;
            // Three bone matrices and a fixed 45-point palette, shared by both
            // holsters. No mesh baking, scene searches, physics or allocation.
            for (int i = 0; i < backSurfaceBones.Length; i++)
            {
                if (backSurfaceBones[i] == null) return false;
                backSurfaceMatrices[i] = backSurfaceBones[i].localToWorldMatrix;
            }
            for (int i = 0; i < backSurfaceSamples.Length; i++)
            {
                BackSurfaceSample s = backSurfaceSamples[i]; BoneWeight w = s.weights;
                Vector3 p = Vector3.zero;
                if (w.weight0 > 0f) p += backSurfaceMatrices[w.boneIndex0].MultiplyPoint3x4(s.local0) * w.weight0;
                if (w.weight1 > 0f) p += backSurfaceMatrices[w.boneIndex1].MultiplyPoint3x4(s.local1) * w.weight1;
                if (w.weight2 > 0f) p += backSurfaceMatrices[w.boneIndex2].MultiplyPoint3x4(s.local2) * w.weight2;
                if (w.weight3 > 0f) p += backSurfaceMatrices[w.boneIndex3].MultiplyPoint3x4(s.local3) * w.weight3;
                backSurfaceWorld[i] = p;
            }
            Vector3 up = backSurfaceWorld[backSurfaceHigh] - backSurfaceWorld[backSurfaceLow];
            Vector3 across = backSurfaceWorld[backSurfaceRight] - backSurfaceWorld[backSurfaceLeft];
            Vector3 forward = Vector3.Cross(across, up);
            if (up.sqrMagnitude < .01f || forward.sqrMagnitude < .00001f) return false;
            forward.Normalize();
            backSurfaceOrigin = backSurfaceWorld[backSurfaceHigh];
            backSurfaceRotation = Quaternion.LookRotation(forward, up.normalized);
            float rear = 0f;
            for (int i = 0; i < backSurfaceWorld.Length; i++)
                rear = Mathf.Min(rear, Vector3.Dot(backSurfaceWorld[i] - backSurfaceOrigin, forward));
            // A curved running back can push the entire rigid plane away
            // from the shoulder. Pitch the upper end towards the jacket and
            // recalculate clearance against the same skinned surface.
            float pitch = Mathf.Clamp((-rear - .010f) * 175f, 0f, 8f);
            if (pitch > .01f)
            {
                backSurfaceRotation *= Quaternion.AngleAxis(pitch, Vector3.right);
                forward = backSurfaceRotation * Vector3.forward;
                rear = 0f;
                for (int i = 0; i < backSurfaceWorld.Length; i++)
                    rear = Mathf.Min(rear, Vector3.Dot(backSurfaceWorld[i] - backSurfaceOrigin, forward));
            }
            // The rigid mount spans waist and upper back. Any intermediate
            // convex surface point moves its complete plane outward by the
            // required amount; the receiver remains 8mm clear of the fabric.
            backSurfacePlane = rear - .008f;
            backSurfaceFrameValid = true;
            origin = backSurfaceOrigin; rotation = backSurfaceRotation; plane = backSurfacePlane;
            return true;
        }

        private void PlaceOnBack(Transform item, bool rightShoulder, bool modelOnly = false)
        {
            if (item == null) return;
            if (!modelOnly && item.parent != transform) item.SetParent(transform, false);
            // Work in metres, outside the imported 0.01/100x rig hierarchy.
            Vector3 origin = chest != null ? chest.position :
                transform.TransformPoint(new Vector3(0f, 1.35f, 0f));
            Quaternion torso = AnimatedBackBasis();
            // A complete tailored character follows the actual back surface.
            // Other rigs keep the existing bounded, below-shoulder fallback.
            float nearestSurfaceZ = -.162f - .012f;
            bool fittedGarment = TryBackGarmentFrame(out Vector3 garmentOrigin,
                out Quaternion garmentRotation, out float garmentPlane);
            if (fittedGarment)
            {
                origin = garmentOrigin; torso = garmentRotation; nearestSurfaceZ = garmentPlane;
            }
            if (!backWeaponFits.TryGetValue(item, out BackWeaponFit fit))
            {
                // Incomplete rigs and restored legacy instances still have a
                // bounded fallback. New pickups always use their measured mesh.
                AarisEquippedGun gun = item == stowedRoot ? stowed : equipped;
                float length = gun != null && gun.Spec != null ?
                    gun.Spec.presentationLengthMetres * gun.Spec.handScale : .91f;
                var fallbackBounds = new Bounds(
                    new Vector3(0f, -.025f, length * .22f),
                    new Vector3(.09f, .25f, length));
                CacheBackWeaponFit(item, fallbackBounds, fallbackBounds);
                fit = backWeaponFits[item];
            }
            Bounds envelope = rightShoulder ? fit.right : fit.left;
            Vector3 torsoUp = torso * Vector3.up;
            float shoulderY = .10f;
            if (leftUpperArm != null && rightUpperArm != null)
                shoulderY = Mathf.Min(
                    Vector3.Dot(leftUpperArm.position - origin, torsoUp),
                    Vector3.Dot(rightUpperArm.position - origin, torsoUp));

            // Fit the actual uppermost stock/optic below the shoulder seam.
            // Moving only an FBX pivot cannot guarantee this for different
            // weapon lengths and is why the old rifle rose alongside the head.
            float top = shoulderY - .025f;
            bool outerSlot = !rightShoulder && stowedRoot != null;
            if (outerSlot)
            {
                // Separate complete rifle envelopes, not just their pivots.
                // The second gun sits one receiver thickness behind the first.
                float innerThickness = backWeaponFits.TryGetValue(stowedRoot,
                    out BackWeaponFit inner) ? inner.right.size.z : .09f;
                nearestSurfaceZ -= innerThickness + .014f;
            }
            float centreX = (rightShoulder ? 1f : -1f) * .020f;
            Transform stockShoulder = rightShoulder ? rightUpperArm : leftUpperArm;
            if (fittedGarment && stockShoulder != null)
            {
                // Mount the measured stock axis at its real shoulder. Merely
                // centring both whole-weapon bounds puts the AR barrel across
                // a rear coat panel and leaves its stock outside the shoulder.
                float stockX = Vector3.Dot(stockShoulder.position - origin, torso * Vector3.right) +
                    (rightShoulder ? -.040f : .040f);
                centreX = stockX - (rightShoulder ? fit.rightStockX : fit.leftStockX);
            }
            Vector3 fittedCentre = new Vector3(centreX,
                top - envelope.extents.y,
                nearestSurfaceZ - envelope.extents.z);
            Vector3 position = origin + torso * (fittedCentre - envelope.center);
            Quaternion rotation = torso * (rightShoulder ? RightSling : LeftSling);
            if (modelOnly)
            {
                if (fit.model == null) return;
                // Move only the imported FBX. The equipped root and its
                // muzzle, casing and combat components continue their normal update.
                Vector3 offset = Quaternion.Inverse(item.rotation) *
                    item.TransformVector(fit.modelPosition);
                fit.model.SetPositionAndRotation(position + rotation * offset,
                    rotation * fit.modelRotation);
                return;
            }
            item.SetPositionAndRotation(position, rotation);
        }

        // Chest anchoring and two-hand IK must use the SAME rig contract.
        // A partially imported Humanoid can expose a right hand/chest but
        // miss left-arm bones. In that case follow the real right-hand
        // transform instead of leaving a chest-anchored floating firearm.
        // Only cached Transform checks: no new bone lookup per frame.
        private bool HasCompleteHumanoidGripRig()
        {
            return chest != null && hand != null &&
                rightUpperArm != null && rightForearm != null &&
                leftUpperArm != null && leftForearm != null && leftHand != null;
        }

        private void AttachModelsToSockets()
        {
            if (equipped == null || weaponRoot == null) return;
            FindHumanoidSockets();
            if (stowedRoot != null) PlaceOnBack(stowedRoot, true);
            if (fistMode || IsSprintHolstered)
            {
                PlaceOnBack(weaponRoot, stowedRoot != null ? false : true);
                return;
            }
            if (weaponRoot.parent != transform)
                weaponRoot.SetParent(transform, false);
            // All five reviewed rifle/SMG FBXs point down local +Z.
            // Anchor the receiver just ahead of the chest, not to the
            // animated pistol wrist: the barrel must follow the camera
            // when firing/ADS/prone, regardless of the body animation.
            if (HasCompleteHumanoidGripRig())
            {
                Vector3 forward = transform.forward;
                Camera view = motor != null ? motor.AimCamera : null;
                if (view != null && (aiming || (combat != null &&
                    (combat.FireHeld ||
                     combat.Stance == AarisBattleActions.PlayerStance.Prone))))
                    forward = view.transform.forward;
                if (forward.sqrMagnitude < 0.01f) forward = transform.forward;
                // A relaxed rifle can rest along a bank instead of burying
                // its muzzle in the soil. ADS and a live shot always retain
                // the camera direction and the existing cover checks.
                if (!aiming && combat != null && !combat.FireHeld &&
                    combat.MovementStance == AarisBattleActions.PlayerStance.Prone &&
                    combat.TryGetProneSupportPlane(out _, out Vector3 plane) &&
                    Vector3.Dot(forward, plane) < 0f)
                {
                    Vector3 along = Vector3.ProjectOnPlane(forward, plane);
                    if (along.sqrMagnitude > .01f)
                    {
                        float relax = Mathf.SmoothStep(0f, 1f,
                            Mathf.InverseLerp(.14f, .32f, Time.time - combat.LastShootTime));
                        forward = Vector3.Slerp(forward, along.normalized, relax);
                    }
                }
                Quaternion aimRotation = Quaternion.LookRotation(forward, Vector3.up);
                // A sprinting, armed Humanoid keeps the gun in both hands,
                // lowered slightly rather than teleporting it to the back.
                // Never apply this presentation pitch during ADS or firing.
                if (sprintReadyBlend > 0.001f)
                    aimRotation *= Quaternion.Euler(11f * sprintReadyBlend, 0f, 0f);
                // Rotation and receiver translation share the same aim-yaw basis.
                // Otherwise the solved hands chase a diagonal pivot during
                // camera yaw, especially in ADS/prone.
                Vector3 aimRight = aimRotation * Vector3.right;
                Vector3 shoulderForward = Vector3.ProjectOnPlane(
                    forward, Vector3.up);
                if (shoulderForward.sqrMagnitude < 0.01f)
                    shoulderForward = transform.forward;
                else
                    shoulderForward.Normalize();
                float aimPitch = Mathf.Clamp(Vector3.Dot(
                    forward.normalized, Vector3.up), -0.75f, 0.75f);
                Vector3 receiver = chest.position +
                    aimRight * 0.12f + shoulderForward * 0.13f -
                    Vector3.up * 0.105f + Vector3.up * aimPitch * 0.025f;
                receiver -= sprintReadyBlend *
                    (shoulderForward * 0.035f + Vector3.up * 0.08f);
                weaponRoot.SetPositionAndRotation(receiver, aimRotation);
            }
            else
            {
                // Missing Humanoid avatar: retain the working legacy grip
                // instead of hiding/dropping an otherwise usable weapon.
                Quaternion grip = Quaternion.Euler(equipped.Spec.handRotation);
                if (hand != null)
                    weaponRoot.SetPositionAndRotation(
                        hand.position + hand.rotation * equipped.Spec.handOffset,
                        hand.rotation * grip);
                else
                    weaponRoot.SetPositionAndRotation(
                        transform.TransformPoint(new Vector3(.29f, 1.1f, .3f)),
                        transform.rotation * grip);
            }
        }

        // No per-frame allocations or Animation Rigging dependency: the
        // existing Humanoid bones form analytic shoulder/elbow/wrist chains.
        // Both wrists are solved AFTER the PlayableGraph (execution order +310).
        private static void ReachArm(Transform upper, Transform forearm,
            Transform wrist, Vector3 desired, Vector3 fallbackPole,
            Vector3 supportPoint, Vector3 supportNormal, AarisBattleActions ground = null)
        {
            if (upper == null || forearm == null || wrist == null) return;
            Vector3 shoulder = upper.position;
            Vector3 elbow = forearm.position;
            float upperLength = Vector3.Distance(shoulder, elbow);
            float foreLength = Vector3.Distance(elbow, wrist.position);
            if (upperLength < 0.05f || foreLength < 0.05f) return;
            Vector3 toGrip = desired - shoulder;
            float rawDistance = toGrip.magnitude;
            if (rawDistance < 0.05f) return;
            Vector3 direction = toGrip / rawDistance;
            float reach = Mathf.Clamp(rawDistance,
                Mathf.Abs(upperLength - foreLength) + 0.01f,
                Mathf.Max(0.06f, upperLength + foreLength - 0.015f));
            Vector3 target = shoulder + direction * reach;
            float along = (upperLength * upperLength -
                foreLength * foreLength + reach * reach) / (2f * reach);
            float perpendicular = Mathf.Sqrt(Mathf.Max(0f,
                upperLength * upperLength - along * along));
            Vector3 pole = Vector3.ProjectOnPlane(elbow - shoulder, direction);
            if (pole.sqrMagnitude < 0.0001f)
                pole = Vector3.ProjectOnPlane(fallbackPole, direction);
            if (pole.sqrMagnitude < 0.0001f) return;
            pole.Normalize();
            Vector3 elbowCenter = shoulder + direction * along;
            if (supportNormal.sqrMagnitude > 0.5f && perpendicular > 0.0001f)
            {
                // Every exact-length elbow lies on this bend circle. Select
                // the nearest bend direction whose normal height clears the
                // real support plane; never move an elbow independently and
                // stretch either segment or detach the wrist from its grip.
                Vector3 circleUp = Vector3.ProjectOnPlane(supportNormal, direction);
                float normalSpan = circleUp.magnitude;
                if (normalSpan > 0.0001f)
                {
                    circleUp /= normalSpan;
                    float centerGap = Vector3.Dot(elbowCenter - supportPoint, supportNormal);
                    // Evaluate the dressed elbow where IK actually put it.
                    // On a ridge the incoming clip can be on another triangle.
                    // A second correction catches a bend that moved uphill.
                    for (int pass = 0; pass < 2; pass++)
                    {
                        float currentUp = Mathf.Clamp(Vector3.Dot(pole, circleUp), -1f, 1f);
                        float gap = centerGap + currentUp * perpendicular * normalSpan;
                        if (gap >= .153f) break;
                        float rise = ground != null ?
                            ground.ProneSurfaceRise(elbowCenter + pole * perpendicular) : 0f;
                        float requiredUp = Mathf.Clamp((.068f + rise - centerGap) /
                            (perpendicular * normalSpan), -1f, 1f);
                        if (requiredUp <= currentUp + .0001f) break;
                        Vector3 tangent = pole - circleUp * currentUp;
                        if (tangent.sqrMagnitude < 0.000001f)
                            tangent = Vector3.Cross(direction, circleUp);
                        tangent.Normalize();
                        pole = circleUp * requiredUp + tangent *
                            Mathf.Sqrt(Mathf.Max(0f, 1f - requiredUp * requiredUp));
                    }
                }
            }
            Vector3 targetElbow = elbowCenter + pole * perpendicular;
            Vector3 oldUpper = forearm.position - shoulder;
            Vector3 newUpper = targetElbow - shoulder;
            if (oldUpper.sqrMagnitude < 0.001f || newUpper.sqrMagnitude < 0.001f)
                return;
            upper.rotation = Quaternion.FromToRotation(oldUpper, newUpper) *
                upper.rotation;
            Vector3 oldForearm = wrist.position - forearm.position;
            Vector3 newForearm = target - forearm.position;
            if (oldForearm.sqrMagnitude < 0.001f ||
                newForearm.sqrMagnitude < 0.001f) return;
            forearm.rotation = Quaternion.FromToRotation(oldForearm, newForearm) *
                forearm.rotation;
        }

        // The receiver is camera/chest anchored, so on a differently
        // proportioned Humanoid the trigger point can sit beyond the right
        // arm's physical reach. The old arm solver correctly clamped its
        // chain but left a visible gap between palm and gun. Translate only
        // the weapon root, by at most 12 cm, toward the shoulder until the
        // trigger is reachable; rotation/aim direction remains untouched.
        private void FitTriggerGripToArmReach()
        {
            if (weaponRoot == null || hand == null || rightUpperArm == null ||
                rightForearm == null) return;
            float upperLength = Vector3.Distance(
                rightUpperArm.position, rightForearm.position);
            float lowerLength = Vector3.Distance(
                rightForearm.position, hand.position);
            if (upperLength < 0.05f || lowerLength < 0.05f) return;
            Vector3 trigger = weaponRoot.TransformPoint(
                new Vector3(0.015f, -0.045f, -0.045f));
            Vector3 fromShoulder = trigger - rightUpperArm.position;
            float distance = fromShoulder.magnitude;
            float maximumReach = upperLength + lowerLength - 0.025f;
            if (distance <= maximumReach || distance < 0.001f) return;
            float correction = Mathf.Min(distance - maximumReach, 0.12f);
            weaponRoot.position -= fromShoulder / distance * correction;
        }

        // A fixed foregrip point on a long sniper/rifle can lie beyond the
        // left arm's actual Humanoid reach, leaving the palm visibly detached.
        // Intersect the gun's forward grip rail with the arm's reach sphere;
        // slide only toward the receiver, never outside the existing rail.
        // Pure pose math: no raycasts, allocations, or extra components.
        private static float ReachableSupportGripZ(Transform upper,
            Transform forearm, Transform wrist, Transform gun, float preferredZ)
        {
            Vector3 shoulder = upper.position;
            float upperLength = Vector3.Distance(shoulder, forearm.position);
            float lowerLength = Vector3.Distance(forearm.position, wrist.position);
            if (upperLength < 0.05f || lowerLength < 0.05f)
                return preferredZ;
            float maximumReach = upperLength + lowerLength - 0.025f;
            Vector3 offset = gun.TransformPoint(
                new Vector3(-0.045f, -0.035f, 0f)) - shoulder;
            Vector3 barrelDirection = gun.forward;
            float along = Vector3.Dot(offset, barrelDirection);
            float radialSquared = Mathf.Max(0f, offset.sqrMagnitude - along * along);
            float halfChordSquared = maximumReach * maximumReach - radialSquared;
            if (halfChordSquared <= 0f) return preferredZ;
            float halfChord = Mathf.Sqrt(halfChordSquared);
            float minimumReachableZ = -along - halfChord;
            float maximumReachableZ = -along + halfChord;
            const float minimumForegripZ = 0.14f;
            // No usable rail segment intersects the reach sphere. Keep the
            // existing grip rather than snapping a hand through the receiver.
            if (maximumReachableZ < minimumForegripZ ||
                minimumReachableZ > preferredZ) return preferredZ;
            return Mathf.Clamp(preferredZ,
                Mathf.Max(minimumForegripZ, minimumReachableZ), maximumReachableZ);
        }

        // A prone rifle follows camera pitch after the body has finished its
        // terrain pose. Its low foregrip can otherwise pull a correctly
        // grounded hand through the floor in this final (+310) arm solve.
        // Translate the whole grip frame, preserving aim and both handholds.
        // Reuse the stance support plane; no new ground query or body lift.
        private void KeepProneGripsAboveSupport(float foregrip)
        {
            if (combat == null || capsule == null || !capsule.enabled ||
                !capsule.isGrounded || motor == null || !motor.isActiveAndEnabled ||
                combat.MovementStance != AarisBattleActions.PlayerStance.Prone)
                return;
            Vector3 normal = combat.ProneGroundNormal;
            Vector3 floor = transform.TransformPoint(capsule.center -
                Vector3.up * (capsule.height * 0.5f));
            Vector3 trigger = weaponRoot.TransformPoint(
                new Vector3(0.015f, -0.045f, -0.045f));
            Vector3 support = weaponRoot.TransformPoint(
                new Vector3(-0.045f, -0.035f, foregrip));
            float lowestGrip = Mathf.Min(Vector3.Dot(trigger - floor, normal),
                Vector3.Dot(support - floor, normal));
            float rise = Mathf.Max(combat.ProneSurfaceRise(trigger), combat.ProneSurfaceRise(support));
            float lift = Mathf.Clamp(.065f + rise - lowestGrip, 0f, .18f);
            if (lift <= 0.0001f) return;
            // The support translation must fit inside BOTH actual arm reach
            // spheres. Their existing analytic IK remains the final authority;
            // never stretch a chain or detach a palm to clear the ground.
            lift = Mathf.Min(lift, AvailableArmSupportLift(rightUpperArm,
                rightForearm, hand, trigger, normal));
            lift = Mathf.Min(lift, AvailableArmSupportLift(leftUpperArm,
                leftForearm, leftHand, support, normal));
            if (lift > 0.0001f) weaponRoot.position += normal * lift;
        }

        private static float AvailableArmSupportLift(Transform upper,
            Transform forearm, Transform wrist, Vector3 grip, Vector3 normal)
        {
            float reach = Vector3.Distance(upper.position, forearm.position) +
                Vector3.Distance(forearm.position, wrist.position) - 0.025f;
            if (reach <= 0.05f) return 0f;
            Vector3 offset = grip - upper.position;
            float along = Vector3.Dot(offset, normal);
            float radialSquared = Mathf.Max(0f, offset.sqrMagnitude - along * along);
            float chordSquared = reach * reach - radialSquared;
            return chordSquared <= 0f ? 0f :
                Mathf.Max(0f, Mathf.Sqrt(chordSquared) - along);
        }

        private void ApplyProceduralWeaponMotion()
        {
            if (!AcceptsPlayerWeaponInput || !HasGun || IsSprintHolstered || weaponRoot == null)
            {
                weaponMotionReady = false;
                smoothedWeaponSway = Vector3.zero;
                visualRecoilDegrees = visualRecoilVelocity = 0f;
                visualKickback = visualKickbackVelocity = 0f;
                return;
            }

            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.15f);
            if (dt <= 0f) return;
            Camera view = motor != null ? motor.AimCamera : null;
            Quaternion currentAim = view != null
                ? view.transform.rotation : transform.rotation;
            Vector3 targetSway = Vector3.zero;
            if (weaponMotionReady)
            {
                Quaternion delta = currentAim * Quaternion.Inverse(previousAimRotation);
                delta.ToAngleAxis(out float angle, out Vector3 axis);
                if (angle > 180f) angle -= 360f;
                // Ignore discontinuities from respawn/camera hand-off. Normal
                // human look motion is far below 75 degrees in one render frame.
                if (Mathf.Abs(angle) < 75f && axis.sqrMagnitude > 0.0001f)
                {
                    Vector3 localAxis = transform.InverseTransformDirection(axis.normalized);
                    float angularRate = angle / dt;
                    // Loot "weight" is spawn probability. Presentation
                    // inertia uses its own kilogram-scale value so a rare gun
                    // does not magically feel heavier in the player's hands.
                    float massKg = equipped != null && equipped.Spec != null
                        ? equipped.Spec.handlingMassKg : 3.6f;
                    float mass01 = Mathf.InverseLerp(2.5f, 5.5f, massKg);
                    float inertiaScale = Mathf.Lerp(1.12f, 0.72f, mass01);
                    float adsScale = aiming ? 0.34f : 1f;
                    targetSway.x = Mathf.Clamp(-localAxis.x * angularRate * 0.010f,
                        -1.8f, 1.8f) * inertiaScale * adsScale;
                    targetSway.y = Mathf.Clamp(-localAxis.y * angularRate * 0.012f,
                        -2.2f, 2.2f) * inertiaScale * adsScale;
                    float lateralSpeed = capsule != null
                        ? Vector3.Dot(capsule.velocity, transform.right) : 0f;
                    targetSway.z = Mathf.Clamp(-lateralSpeed * 0.32f,
                        -1.5f, 1.5f) * inertiaScale * adsScale;
                }
            }
            previousAimRotation = currentAim;
            weaponMotionReady = true;

            // The fast running cadence already animates a low-ready rifle;
            // damp look-driven inertial twist so sprinting cannot whip it
            // through the chest. Recoil and the aim authority are unchanged.
            if (IsSprintLowReady) targetSway *= 0.45f;

            // Heavier firearms resist rapid direction changes a little longer,
            // while ADS shoulder contact damps the same mass more aggressively.
            float responseMassKg = equipped != null && equipped.Spec != null
                ? equipped.Spec.handlingMassKg : 3.6f;
            float responseMass01 = Mathf.InverseLerp(2.5f, 5.5f, responseMassKg);
            float swayTime = Mathf.Lerp(0.065f, 0.095f, responseMass01);
            if (aiming) swayTime *= 0.68f;
            float swayAlpha = 1f - Mathf.Exp(-dt / swayTime);
            smoothedWeaponSway = Vector3.Lerp(
                smoothedWeaponSway, targetSway, swayAlpha);

            // Each accepted shot already supplied its impulse, including both
            // bounded catch-up rounds at low FPS. Category-specific springs
            // return the receiver without allocating or changing hitscan aim.
            AdvanceViewRecovery(dt, equipped.CombatFeel.viewRecovery);

            weaponRoot.rotation *= Quaternion.Euler(
                smoothedWeaponSway.x - visualRecoilDegrees,
                smoothedWeaponSway.y, smoothedWeaponSway.z);
            weaponRoot.position -= weaponRoot.forward * visualKickback;
        }

        // Preserve the reviewed 30 FPS grip response in wall-clock time.
        // Fixed degrees-per-frame makes 60/90 FPS phones snap the wrists and
        // fingers much faster than 30 FPS devices. Clamp hitch contribution so
        // a resume/GC spike cannot teleport the hand through the weapon.
        private static float GripFrameScale()
        {
            return 30f * Mathf.Clamp(Time.deltaTime, 0f, 0.05f);
        }

        private static float GripBlendAlpha(float alphaAt30Fps)
        {
            // Convert a reviewed per-30Hz-frame blend to the same exponential
            // wall-clock response at any render rate.
            float remaining = 1f - Mathf.Clamp01(alphaAt30Fps);
            return 1f - Mathf.Pow(remaining, GripFrameScale());
        }

        // Two-bone position IK still leaves one free wrist-twist degree.
        // Derive a palm basis from actual Humanoid finger bones instead of
        // assuming any model-local hand axis. The thumb follows the barrel and
        // the fingers wrap across the handguard; choose the mirrored across-axis
        // requiring the least wrist correction so different avatars do not flip.
        private void AlignSupportWristRotation()
        {
            if (leftHand == null || leftThumb == null || leftMiddle == null ||
                weaponRoot == null) return;
            leftHand.GetPositionAndRotation(out Vector3 wrist, out Quaternion current);
            Vector3 finger = leftMiddle.position - wrist;
            Vector3 thumb = leftThumb.position - wrist;
            if (finger.sqrMagnitude < 0.0001f || thumb.sqrMagnitude < 0.0001f)
                return;
            finger.Normalize();
            thumb = Vector3.ProjectOnPlane(thumb, finger);
            if (thumb.sqrMagnitude < 0.0001f) return;
            thumb.Normalize();

            Quaternion currentBasis = Quaternion.LookRotation(finger, thumb);
            Vector3 barrel = weaponRoot.forward;
            Vector3 across = weaponRoot.right;
            if (barrel.sqrMagnitude < 0.01f || across.sqrMagnitude < 0.01f)
                return;
            barrel.Normalize();
            across.Normalize();

            Quaternion targetBasisA = Quaternion.LookRotation(across, barrel);
            Quaternion targetBasisB = Quaternion.LookRotation(-across, barrel);
            Quaternion inverse = Quaternion.Inverse(currentBasis);
            Quaternion targetA = targetBasisA * inverse * current;
            Quaternion targetB = targetBasisB * inverse * current;
            // The larger absolute dot is the shorter rotation. Keep A on ties.
            Quaternion target = Mathf.Abs(Quaternion.Dot(current, targetA)) >=
                Mathf.Abs(Quaternion.Dot(current, targetB)) ? targetA : targetB;
            float frameScale = GripFrameScale();
            leftHand.rotation = Quaternion.RotateTowards(
                current, target, (aiming ? 52f : 38f) * frameScale);
        }

        private static void BendDigitTowardGrip(Transform[] digits,
            int offset, Vector3 gripTarget, float proximalDegrees,
            float middleDegrees)
        {
            if (digits == null || offset < 0 || offset + 2 >= digits.Length) return;
            float frameScale = GripFrameScale();
            Transform proximal = digits[offset], middle = digits[offset + 1],
                distal = digits[offset + 2];
            if (proximal == null || middle == null || distal == null) return;
            Vector3 joint = middle.position;
            BendGripJoint(proximal, joint - proximal.position, gripTarget - joint,
                .42f, proximalDegrees * frameScale);
            // The first rotation moved both children. Sample the second segment
            // from the new pose, including the distal endpoint.
            Vector3 tip = distal.position;
            BendGripJoint(middle, tip - middle.position, gripTarget - tip,
                .58f, middleDegrees * frameScale);
        }

        private static void BendGripJoint(Transform joint, Vector3 segment, Vector3 toward,
            float fraction, float limit)
        {
            float segmentSq = segment.sqrMagnitude, towardSq = toward.sqrMagnitude;
            if (!(segmentSq > .000001f && towardSq > .000001f && limit > 0f)) return;
            joint.rotation = GripRotation(joint.rotation, segment, toward, fraction, limit);
        }

        // Slerping the direction, finding its rotation and then rotating toward
        // that rotation all follow the same shortest arc. Clamp the swept angle
        // once. Both atan2 inputs contain the same factor |segment| * |toward|.
        internal static Quaternion GripRotation(Quaternion current, Vector3 segment,
            Vector3 toward, float fraction, float limit)
        {
            Vector3 axis = Vector3.Cross(segment, toward);
            float axisSq = axis.sqrMagnitude;
            if (axisSq <= .0001f * segment.sqrMagnitude * toward.sqrMagnitude)
            {
                // Parallel and opposing directions have no reliable cross axis.
                // Match Unity's axis choice and small-angle behavior exactly.
                Vector3 unit = segment.normalized;
                Vector3 desired = Vector3.Slerp(unit, toward.normalized, fraction);
                Quaternion target = Quaternion.FromToRotation(unit, desired) * current;
                return Quaternion.RotateTowards(current, target, limit);
            }
            float length = Mathf.Sqrt(axisSq);
            float angle = Mathf.Atan2(length, Vector3.Dot(segment, toward)) * Mathf.Rad2Deg;
            return Quaternion.AngleAxis(Mathf.Min(angle * fraction, limit), axis / length) * current;
        }

        private void ApplyFingerGrip(float foregrip)
        {
            if (weaponRoot == null || !fingerRigResolved) return;
            Vector3 up = weaponRoot.up;
            Vector3 trigger = weaponRoot.TransformPoint(
                new Vector3(0.015f, -0.045f, -0.045f));
            BendDigitTowardGrip(rightGripDigits, 0,
                trigger - up * 0.006f, 8f, 11f);
            Vector3 pistolGrip = trigger - up * 0.060f +
                weaponRoot.forward * 0.010f;
            BendDigitTowardGrip(rightGripDigits, 3, pistolGrip, 25f, 38f);
            BendDigitTowardGrip(rightGripDigits, 6,
                pistolGrip - up * 0.010f, 28f, 42f);
            BendDigitTowardGrip(rightGripDigits, 9,
                pistolGrip - up * 0.020f, 30f, 45f);
            Vector3 supportWrap = weaponRoot.TransformPoint(
                new Vector3(0.025f, -0.045f, foregrip));
            BendDigitTowardGrip(leftGripDigits, 0, supportWrap, 18f, 28f);
            BendDigitTowardGrip(leftGripDigits, 3, supportWrap, 22f, 34f);
            BendDigitTowardGrip(leftGripDigits, 6,
                supportWrap - up * 0.008f, 24f, 38f);
            BendDigitTowardGrip(leftGripDigits, 9,
                supportWrap - up * 0.016f, 26f, 40f);
        }

        private void AlignSupportHand()
        {
            if (!HasGun || IsSprintHolstered || weaponRoot == null ||
                !HasCompleteHumanoidGripRig()) return;
            // Receiver at right trigger, front grip down barrel +Z.
            // First make the trigger physically reachable on this Humanoid;
            // then match the left support grip to the weapon's barrel length.
            FitTriggerGripToArmReach();
            // A pistol is supported around the trigger hand, not at a rifle's
            // fore-end beyond its muzzle. The same stance-aware arm solve runs.
            bool pistolGrip = equipped.Spec.category == "Pistol";
            float foregrip = pistolGrip ? -0.025f :
                Mathf.Clamp(equipped.Spec.presentationLengthMetres * 0.40f, 0.22f, 0.48f);
            // The rifle rail starts in front of the receiver. Applying that
            // minimum to a pistol moves its support palm beyond the muzzle.
            if (!pistolGrip)
                foregrip = ReachableSupportGripZ(
                    leftUpperArm, leftForearm, leftHand, weaponRoot, foregrip);
            KeepProneGripsAboveSupport(foregrip);
            // The regular firearm root still fits the reach/support bounds.
            // While holding equipment, the separate prop controls the palms.
            if (heldSupplyModel != null) return;
            Vector3 supportPoint = Vector3.zero, supportNormal = Vector3.zero;
            bool supportedProne = combat != null && capsule != null && capsule.enabled &&
                capsule.isGrounded && motor != null && motor.isActiveAndEnabled &&
                combat.MovementStance == AarisBattleActions.PlayerStance.Prone &&
                combat.TryGetProneSupportPlane(out supportPoint, out supportNormal);
            if (!supportedProne) supportNormal = Vector3.zero;
            ReachArm(rightUpperArm, rightForearm, hand,
                weaponRoot.TransformPoint(new Vector3(0.015f, -0.045f, -0.045f)),
                transform.right, supportPoint, supportNormal, combat);
            ReachArm(leftUpperArm, leftForearm, leftHand,
                weaponRoot.TransformPoint(new Vector3(-0.045f, -0.035f, foregrip)),
                -transform.right, supportPoint, supportNormal, combat);
            AlignSupportWristRotation();

            // Position-only IK can still leave the trigger palm visibly
            // twisted around the receiver. The catalog's handRotation is the
            // same canonical weapon-to-right-hand relation used by the legacy
            // fallback above, so invert it to recover the desired wrist world
            // rotation after the analytic arm solve. Keep a small amount of
            // authored wrist motion while hip-firing; ADS tightens the grip.
            Quaternion grip = Quaternion.Euler(equipped.Spec.handRotation);
            Quaternion desiredWrist = weaponRoot.rotation * Quaternion.Inverse(grip);
            hand.rotation = Quaternion.Slerp(hand.rotation, desiredWrist,
                GripBlendAlpha(aiming ? 0.92f : 0.76f));
            ApplyFingerGrip(foregrip);
        }

        private void SetSupplySling(Transform gun)
        {
            if (supplySlingRoot != gun)
            {
                if (supplySlingRoot != null &&
                    backWeaponFits.TryGetValue(supplySlingRoot, out BackWeaponFit previous) &&
                    previous.model != null)
                    previous.model.SetLocalPositionAndRotation(previous.modelPosition, previous.modelRotation);
                supplySlingRoot = gun;
            }
            if (gun != null)
                PlaceOnBack(gun, stowedRoot == null, modelOnly: true);
        }

        private GameObject SupplyModel(AarisSupplyKind kind, ref GameObject cached)
        {
            if (cached != null) return cached;
            cached = AarisSupplyGeometry.Create(kind);
            if (cached != null)
            {
                cached.SetActive(false);
                cached.transform.SetParent(transform, false);
            }
            return cached;
        }

        private GameObject SelectHeldSupply()
        {
            if (tacticalHud == null || !tacticalHud.TryGetHeldSupply(out AarisSupplyKind kind) ||
                motor == null || motor.IsInAir || aiming ||
                IsSprintLowReady || IsSprintHolstered ||
                (combat != null && (combat.FireHeld ||
                    combat.Stance == AarisBattleActions.PlayerStance.Prone ||
                    combat.MovementStance == AarisBattleActions.PlayerStance.Prone))) return null;
            FindHumanoidSockets();
            if (!HasCompleteHumanoidGripRig() || rightThumb == null ||
                rightGripDigits[3] == null) return null;
            switch (kind)
            {
                case AarisSupplyKind.Medkit: return SupplyModel(kind, ref medkitModel);
                case AarisSupplyKind.FragPickup: return SupplyModel(kind, ref fragModel);
                case AarisSupplyKind.GlooCanister: return SupplyModel(kind, ref glooCanisterModel);
                default: return null;
            }
        }

        private void ShowHeldSupply(GameObject model)
        {
            if (heldSupplyModel == model) return;
            if (heldSupplyModel != null) heldSupplyModel.SetActive(false);
            heldSupplyModel = model;
            if (model != null)
            {
                model.layer = hand.gameObject.layer;
                model.SetActive(true);
            }
        }

        private static void OrientSupplyPalm(Transform wrist, Transform middle,
            Transform thumb, Vector3 fingers, Vector3 towardThumb)
        {
            if (middle == null || thumb == null) return;
            Vector3 currentFingers = middle.position - wrist.position;
            Vector3 currentThumb = Vector3.ProjectOnPlane(
                thumb.position - wrist.position, currentFingers);
            if (currentFingers.sqrMagnitude < 0.00001f || currentThumb.sqrMagnitude < 0.00001f)
                return;
            Quaternion current = Quaternion.LookRotation(currentFingers, currentThumb);
            wrist.rotation = Quaternion.LookRotation(fingers, towardThumb) *
                Quaternion.Inverse(current) * wrist.rotation;
        }

        private void PoseHeldSupply(GameObject model)
        {
            bool medical = model == medkitModel;
            bool frag = model == fragModel;
            Vector3 forward = transform.forward;
            Vector3 right = transform.right;
            Vector3 up = transform.up;
            // Keep the props outside the coat silhouette from the normal
            // shoulder camera while staying inside the current arm's reach.
            Vector3 wristTarget = rightUpperArm.position +
                right * (medical ? .28f : frag ? .30f : .27f) +
                forward * (medical ? .16f : .19f) - up * (medical ? .32f : .12f);
            ReachArm(rightUpperArm, rightForearm, hand, wristTarget,
                right, Vector3.zero, Vector3.zero);

            // Support the medical case by its molded handle and near corner.
            // The other props use the authored floor mesh upright in the palm.
            Vector3 grip;
            Quaternion rotation;
            if (medical)
            {
                grip = new Vector3(0f, .084f, -.203f);
                rotation = transform.rotation * Quaternion.Euler(-22f, -16f, -27f);
            }
            else if (frag)
            {
                grip = new Vector3(.039f, .084f, -.017f);
                rotation = transform.rotation * Quaternion.Euler(-70f, 12f, -20f);
            }
            else
            {
                grip = new Vector3(.052f, .080f, -.026f);
                rotation = transform.rotation * Quaternion.Euler(-62f, -20f, 14f);
            }
            Vector3 fingers = medical ? (forward - up * .30f).normalized :
                (forward + right * .18f + up * .13f).normalized;
            Vector3 thumb = medical ? -right : up;
            OrientSupplyPalm(hand, rightGripDigits[3], rightThumb, fingers, thumb);
            Vector3 palm = rightGripDigits[3].position + fingers * .014f +
                Vector3.Cross(fingers, thumb).normalized * .016f;

            Transform body = model.transform;
            body.localScale = Vector3.one * (medical ? .83f : 1f);
            body.SetPositionAndRotation(palm, rotation);
            body.position += palm - body.TransformPoint(grip);
            for (int i = 0; i < rightGripDigits.Length; i += 3)
                BendDigitTowardGrip(rightGripDigits, i, palm, 24f, 34f);

            if (!medical) return;
            Vector3 support = body.TransformPoint(new Vector3(-.172f, .014f, -.045f));
            ReachArm(leftUpperArm, leftForearm, leftHand,
                support - forward * .052f - up * .024f, -right, Vector3.zero, Vector3.zero);
            OrientSupplyPalm(leftHand, leftMiddle, leftThumb, forward, right);
        }

        private void LateUpdate()
        {
            if (equipped == null)
            {
                IsSprintLowReady = false;
                IsSprintHolstered = false;
                sprintReadyBlend = 0f;
                GameObject unarmedSupply = SelectHeldSupply();
                ShowHeldSupply(unarmedSupply);
                SetSupplySling(null);
                if (unarmedSupply != null) PoseHeldSupply(unarmedSupply);
                return;
            }
            // Never holster on a slow crouch/crawl, while ADS, or during
            // a trigger pull. The actual motor speed gates this, not just
            // a still-latched sprint HUD toggle.
            Vector3 speed = capsule != null ? capsule.velocity : Vector3.zero;
            float planarSpeedSqr = speed.x * speed.x + speed.z * speed.z;
            bool sprintIntent = motor != null && motor.IsAutoSprinting ||
                Input.GetKey(KeyCode.LeftShift);
            bool sprinting = !fistMode && !aiming && combat != null &&
                !combat.FireHeld &&
                combat.Stance == AarisBattleActions.PlayerStance.Standing &&
                capsule != null && capsule.isGrounded &&
                sprintIntent && planarSpeedSqr > 3.75f * 3.75f;
            FindHumanoidSockets(); // one cached lookup; resolves late-loaded avatars
            IsSprintLowReady = sprinting && HasCompleteHumanoidGripRig();
            IsSprintHolstered = sprinting && !IsSprintLowReady;
            // Wall-clock easing avoids a sudden 11-degree muzzle snap when
            // the motor crosses the sprint speed threshold. No allocations.
            float sprintAlpha = 1f - Mathf.Exp(
                -12f * Mathf.Clamp(Time.deltaTime, 0f, 0.05f));
            sprintReadyBlend = Mathf.Lerp(sprintReadyBlend,
                IsSprintLowReady ? 1f : 0f, sprintAlpha);
            if (aiming || (combat != null && combat.FireHeld))
                sprintReadyBlend = 0f;
            // Pickup/toggle events can place a gun before this frame's final
            // CharacterVisual pose. Re-evaluate here; both slots still share
            // the one post-animation surface palette inside this call.
            backSurfaceFrame = -1;
            AttachModelsToSockets();
            // Apply inertia before solving both arms so the palms follow the
            // final visually displaced receiver/foregrip, not yesterday's pose.
            ApplyProceduralWeaponMotion();
            GameObject supply = SelectHeldSupply();
            ShowHeldSupply(supply);
            AlignSupportHand();
            SetSupplySling(supply != null && HasGun ? weaponRoot : null);
            if (supply != null) PoseHeldSupply(supply);
        }

        // A second pickup can follow immediately after landing. Opportunistic
        // work shares the streaming slot and stops once a single set is ready.
        // A rushed pickup still completes all missing steps synchronously.
        private void PrepareGroundEffects()
        {
            if (preparedSteps >= AarisEquippedGun.PreparationSteps || equipped == null ||
                Time.unscaledTime < nextEffectsStep || lootWorld == null || !lootWorld.isActiveAndEnabled ||
                aiming || (combat != null && combat.FireHeld) || Time.timeScale <= 0f ||
                AarisMobileStreamingFrameGate.CameraTurning || AarisMobileStreamingFrameGate.WorldWorkReserved ||
                AarisMobileStreamingFrameGate.LateFrameBusy || AarisAndroidThermalGovernor.SuspendSpeculativePrefetch)
                return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (AarisMobileStreamingFrameGate.LimitViewPrefetch) return;
#endif
            const AarisMobileStreamingFrameGate.Work work = AarisMobileStreamingFrameGate.Work.GroundLoot;
            if (!AarisMobileStreamingFrameGate.TryClaimMeasuredWork(work)) return;
            using (new AarisMobileStreamingFrameGate.WorkTimer(work))
                PrepareNextEffectsStep();
            nextEffectsStep = Time.unscaledTime + .09f;
        }

        private void Update()
        {
            if (!AcceptsPlayerWeaponInput)
            {
                if (!weaponInputSuspended)
                {
                    CancelAim();
                    ResetWeaponPresentation();
                }
                weaponInputSuspended = true;
                return;
            }
            weaponInputSuspended = false;
            if (Input.GetKeyDown(KeyCode.E)) RequestPickup();
            if (Input.GetKeyDown(KeyCode.G)) DropCurrent();
            if (Input.GetKeyDown(KeyCode.R)) Reload();
            if (Input.GetKeyDown(KeyCode.Alpha1)) SwapWeapons();
            if (Input.GetKeyDown(KeyCode.Alpha2)) ToggleFists();
            // Mouse-right is already used by the camera-look motor.
            // ADS on desktop uses V; mobile has the explicit ADS button.
            if (Input.GetKeyDown(KeyCode.V)) ToggleAim();
#if UNITY_ANDROID || UNITY_EDITOR
            PrepareGroundEffects();
#endif
        }

        private void OnDisable()
        {
            ShowHeldSupply(null);
            SetSupplySling(null);
            aiming = false;
            IsSprintLowReady = false;
            IsSprintHolstered = false;
            sprintReadyBlend = 0f;
            ResetWeaponPresentation();
            if (motor != null) motor.SetWeaponAimFov(-1f);
            if (combat != null) combat.SetFireHeld(false);
        }

        private void OnApplicationPause(bool paused)
        {
            if (!paused) return;
            CancelAim();
            ResetWeaponPresentation();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused) return;
            CancelAim();
            ResetWeaponPresentation();
        }
    }
}
