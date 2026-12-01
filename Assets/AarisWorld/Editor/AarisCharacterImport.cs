using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Deterministic native-FBX import. It only touches the vendored character
    /// directory; terrain meshes, scene assets and existing prefabs are untouched.
    /// </summary>
    public sealed class AarisCharacterImport : AssetPostprocessor
    {
        private const string Prefix = "Assets/Resources/AarisCharacters/Primary/";
        private const string Player = Prefix + "Player.fbx";
        private const string Anim = Prefix + "Animations/";

        private static readonly string[] KayKitClips =
        {
            "walk", "run", "crouch", "crouch_walk", "prone", "crawl", "punch"
        };

        // Sprint uses the project's previously audited Quaternius CC0
        // Sprint_Loop asset. Its skeleton is intentionally different from
        // KayKit, so forcing the KayKit map onto it collapses the gait.
        private static readonly (string bone, string human)[] QuaterniusHumanoid =
        {
            ("pelvis", "Hips"),
            ("spine_01", "Spine"), ("spine_02", "Chest"), ("spine_03", "UpperChest"),
            ("neck_01", "Neck"), ("Head", "Head"),
            ("clavicle_l", "LeftShoulder"), ("clavicle_r", "RightShoulder"),
            ("upperarm_l", "LeftUpperArm"), ("lowerarm_l", "LeftLowerArm"), ("hand_l", "LeftHand"),
            ("upperarm_r", "RightUpperArm"), ("lowerarm_r", "RightLowerArm"), ("hand_r", "RightHand"),
            ("thigh_l", "LeftUpperLeg"), ("calf_l", "LeftLowerLeg"), ("foot_l", "LeftFoot"),
            ("thigh_r", "RightUpperLeg"), ("calf_r", "RightLowerLeg"), ("foot_r", "RightFoot"),
            ("ball_l", "LeftToes"), ("ball_r", "RightToes")
        };

        private static readonly (string bone, string human)[] KayKitHumanoid =
        {
            ("hips", "Hips"), ("spine", "Spine"), ("chest", "Chest"), ("head", "Head"),
            ("upperarm.l", "LeftUpperArm"), ("lowerarm.l", "LeftLowerArm"), ("hand.l", "LeftHand"),
            ("upperarm.r", "RightUpperArm"), ("lowerarm.r", "RightLowerArm"), ("hand.r", "RightHand"),
            ("upperleg.l", "LeftUpperLeg"), ("lowerleg.l", "LeftLowerLeg"), ("foot.l", "LeftFoot"),
            ("upperleg.r", "RightUpperLeg"), ("lowerleg.r", "RightLowerLeg"), ("foot.r", "RightFoot"),
            ("toes.l", "LeftToes"), ("toes.r", "RightToes")
        };

        private void OnPreprocessModel()
        {
            if (!assetPath.StartsWith(Prefix, StringComparison.Ordinal) ||
                !assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return;

            var importer = assetImporter as ModelImporter;
            if (importer == null) return;
            importer.animationType = ModelImporterAnimationType.Human;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.autoGenerateAvatarMappingIfUnspecified = true;
            bool isMotion = assetPath.StartsWith(Anim, StringComparison.Ordinal);
            string clipName = Path.GetFileNameWithoutExtension(assetPath);
            bool kayKit = isMotion && Array.IndexOf(KayKitClips, clipName) >= 0;
            bool quaterniusSprint = isMotion &&
                string.Equals(clipName, "sprint", StringComparison.Ordinal);
            // Unity's Humanoid importer otherwise discards authored limb
            // translations on these locomotion clips and explicitly warns that
            // Translation DoF should be enabled. Preserve it only for moving
            // gaits; static crouch/prone and attacks keep the stricter default.
            bool preserveTranslationDof = isMotion &&
                (string.Equals(clipName, "walk", StringComparison.Ordinal) ||
                 string.Equals(clipName, "run", StringComparison.Ordinal) ||
                 string.Equals(clipName, "sprint", StringComparison.Ordinal) ||
                 string.Equals(clipName, "crouch_walk", StringComparison.Ordinal) ||
                 string.Equals(clipName, "crawl", StringComparison.Ordinal));
            if (kayKit || quaterniusSprint)
            {
                var humanoid = importer.humanDescription;
                var mapping = quaterniusSprint ? QuaterniusHumanoid : KayKitHumanoid;
                var mappedBones = mapping.Select(pair => new HumanBone
                {
                    boneName = pair.bone,
                    humanName = pair.human,
                    limit = new HumanLimit { useDefaultValues = true }
                }).ToList();
                if (quaterniusSprint)
                {
                    // The explicit body map wins, but sprint's authored finger
                    // mappings carry free-gait hand motion. Retain only valid,
                    // nonconflicting entries backed by this saved rest rig.
                    var restNames = new HashSet<string>((humanoid.skeleton ??
                        Array.Empty<SkeletonBone>()).Select(bone => bone.name), StringComparer.Ordinal);
                    var humanNames = new HashSet<string>(mappedBones.Select(bone => bone.humanName),
                        StringComparer.Ordinal);
                    var boneNames = new HashSet<string>(mappedBones.Select(bone => bone.boneName),
                        StringComparer.Ordinal);
                    string[] validHumanNames = HumanTrait.BoneName;
                    foreach (var authored in humanoid.human ?? Array.Empty<HumanBone>())
                    {
                        if (string.IsNullOrEmpty(authored.boneName) ||
                            string.IsNullOrEmpty(authored.humanName) ||
                            Array.IndexOf(validHumanNames, authored.humanName) < 0 ||
                            !restNames.Contains(authored.boneName) ||
                            humanNames.Contains(authored.humanName) || boneNames.Contains(authored.boneName))
                            continue;
                        mappedBones.Add(authored);
                        humanNames.Add(authored.humanName);
                        boneNames.Add(authored.boneName);
                    }
                }
                humanoid.human = mappedBones.ToArray();
                // Keep the saved rest skeleton for moving clips. Rebuilding
                // it invokes Unity's auto-setup, which resets translation DoF
                // during import. Tracked metadata retains this skeleton even
                // after a cold Library rebuild; static poses keep their reset.
                if (!preserveTranslationDof)
                    humanoid.skeleton = Array.Empty<SkeletonBone>();
                humanoid.hasTranslationDoF = preserveTranslationDof;
                importer.humanDescription = humanoid;
            }
            importer.importAnimation = isMotion;
            importer.materialImportMode = isMotion
                ? ModelImporterMaterialImportMode.None
                : ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            importer.importBlendShapes = true;
            if (isMotion)
            {
                // In-place human motions. The CharacterController, not the
                // animation track, controls x/z/y world-space displacement.
                var clips = importer.defaultClipAnimations;
                bool loop = assetPath.EndsWith("idle.fbx", StringComparison.OrdinalIgnoreCase)
                    || assetPath.EndsWith("walk.fbx", StringComparison.OrdinalIgnoreCase)
                    || assetPath.EndsWith("run.fbx", StringComparison.OrdinalIgnoreCase)
                    || assetPath.EndsWith("sprint.fbx", StringComparison.OrdinalIgnoreCase)
                    || assetPath.EndsWith("crouch.fbx", StringComparison.OrdinalIgnoreCase)
                    || assetPath.EndsWith("crouch_walk.fbx", StringComparison.OrdinalIgnoreCase)
                    || assetPath.EndsWith("jump.fbx", StringComparison.OrdinalIgnoreCase)
                    || (kayKit && clipName != "punch");
                foreach (var clip in clips)
                {
                    clip.loopTime = loop;
                    clip.loopPose = loop;
                    clip.lockRootRotation = true;
                    clip.lockRootHeightY = true;
                    clip.lockRootPositionXZ = true;
                    // Primary and KayKit clips must preserve authored forward
                    // orientation; averaging hips across cycles can bake a
                    // crooked root direction into in-place walk/run/jump.
                    clip.keepOriginalPositionY = true;
                    clip.keepOriginalOrientation = true;
                    if (kayKit || quaterniusSprint)
                        clip.name = clipName;
                }
                if (clips.Length > 0) importer.clipAnimations = clips;
            }
            importer.addCollider = false;
            // The local hero builds its fitted face and retained glove mesh once.
            // Only this source model needs CPU vertex/skin data in player builds.
            importer.isReadable = string.Equals(assetPath,
                Prefix + "TacticalSoldier/TacticalSoldier.fbx", StringComparison.Ordinal);
            importer.optimizeMeshPolygons = true;
            importer.optimizeMeshVertices = true;
            importer.importCameras = false;
            importer.importLights = false;
            // Root motion is implemented by AarisThirdPersonPlayer's controller,
            // never a second transform-driven animation controller.
        }

        [MenuItem("Aaris/Validate Realistic Soldier FBX")]
        public static void ValidateRealisticSoldier()
        {
            const string path=Prefix+"RealisticSoldier/RealisticSoldier.fbx";
            var model=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if(model==null)throw new InvalidOperationException("TACTICAL_FBX_MISSING");
            var avatar=AssetDatabase.LoadAllAssetsAtPath(path).OfType<Avatar>()
                .FirstOrDefault(x=>x!=null&&x.isValid&&x.isHuman);
            if(avatar==null)throw new InvalidOperationException("TACTICAL_HUMANOID_AVATAR_INVALID");
            var renderers=model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            int materials=0,textured=0;
            foreach(var r in renderers)
                foreach(var mat in r.sharedMaterials){
                    if(mat==null)continue;
                    materials++;
                    if(mat.mainTexture!=null)textured++;
                }
            if(renderers.Length<1||materials<7)
                throw new InvalidOperationException("TACTICAL_SKINNED_PARTS_MISSING");
            Debug.Log("AARIS_REAL_SOLDIER_VALID avatar=human skinned="+renderers.Length+
                " materials="+materials+" texturedSlots="+textured);
        }

        [MenuItem("Aaris/Validate Vendored Male Character")]
        public static void Validate()
        {
            string[] files =
            {
                "idle.fbx", "walk.fbx", "run.fbx", "jump.fbx",
                "jump_start.fbx", "jump_land.fbx", "crouch.fbx",
                "crouch_walk.fbx", "punch.fbx", "shoot.fbx",
                "sprint.fbx", "prone.fbx", "crawl.fbx"
            };
            if (!File.Exists(Player))
                throw new InvalidOperationException("Player.fbx is not committed locally. Run the CC0 vendor pipeline.");
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(Player);
            if (model == null) throw new InvalidOperationException("Unable to load Player.fbx as a Unity model.");
            var avatar = AssetDatabase.LoadAllAssetsAtPath(Player).OfType<Avatar>()
                .FirstOrDefault(x => x != null && x.isValid && x.isHuman);
            if (avatar == null)
                throw new InvalidOperationException("Player.fbx lacks valid Unity Humanoid Avatar. Fix rig mapping.");

            foreach (string name in files)
            {
                string path = Anim + name;
                if (!File.Exists(path))
                    throw new InvalidOperationException("Locally vendored animation missing: " + path);
                var clips = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                    .Where(c => c != null && !c.legacy && c.humanMotion && c.length > 0.04f).ToArray();
                if (clips.Length == 0)
                    throw new InvalidOperationException("No valid retargetable animation clip: " + name);
            }
            if (AssetDatabase.LoadAssetAtPath<MonoScript>("Assets/AarisWorld/Scripts/AarisCharacterVisual.cs") == null)
                throw new InvalidOperationException("AarisCharacterVisual.cs is missing.");
            Debug.Log("Aaris character verified: model=1, Humanoid Avatar=valid, 13 animation FBXs. Runtime requires no external URLs.");
        }
    }
}
