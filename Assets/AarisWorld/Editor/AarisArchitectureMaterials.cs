#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    /// <summary>Creates a small shared material set; never changes the original imported materials.</summary>
    public static class AarisArchitectureMaterials
    {
        public const string Root = "Assets/AarisWorld/Generated/BattleRoyaleHomes";
        const string Textures = Root + "/Textures";
        const string ShaderName = "Aaris/Mobile Weathered Architecture";

        [MenuItem("Aaris/World Art/Prepare shared architecture materials")]
        public static void Prepare()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Stop Play Mode before preparing authored materials.");
            EnsureFolder(Root);
            EnsureFolder(Textures);
            Shader shader = Shader.Find(ShaderName);
            if (shader == null) throw new InvalidOperationException("Architecture shader is not imported.");
            string[] surfaces = { "plastered_wall", "damaged_plaster", "weathered_planks", "roof_tiles" };
            foreach (string surface in surfaces)
            {
                ConfigureTexture(surface + "_diff_1k.jpg", false);
                ConfigureTexture(surface + "_nor_gl_1k.png", true);
            }
            CreateMaterial("Wall", "plastered_wall", shader, Color.white, .86f, .08f, .014f, .5f, .52f);
            CreateMaterial("Roof", "roof_tiles", shader, new Color(.90f,.90f,.90f), .90f, .12f, .024f, .5f, .35f);
            CreateMaterial("Trim", "plastered_wall", shader, new Color(.80f,.82f,.81f), .48f, .08f, .020f, .5f, .25f);
            CreateMaterial("Timber", "weathered_planks", shader, new Color(1.30f,1.27f,1.19f), .75f, .12f, .032f, .5f);
            CreateMaterial("Brick", "damaged_plaster", shader, Color.white, .78f, .06f, .016f, 1f / 1.9f);
            AssetDatabase.SaveAssets();
            Debug.Log("AARIS_ARCHITECTURE_MATERIALS_READY: 5 shared materials; 8 mipmapped 1K textures; Android ASTC6x6.");
        }

        static void ConfigureTexture(string name, bool normal)
        {
            string path = Textures + "/" + name;
            if (!File.Exists(path)) throw new FileNotFoundException("Verified CC0 source texture is missing", path);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                importer = AssetImporter.GetAtPath(path) as TextureImporter;
            }
            if (importer == null) throw new InvalidOperationException("Cannot import " + path);
            var android = importer.GetPlatformTextureSettings("Android");
            TextureImporterType wantedType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (importer.textureType == wantedType && importer.sRGBTexture == !normal &&
                importer.alphaSource == TextureImporterAlphaSource.None && !importer.isReadable &&
                importer.mipmapEnabled && importer.streamingMipmaps && importer.wrapMode == TextureWrapMode.Repeat &&
                importer.filterMode == FilterMode.Trilinear && importer.anisoLevel == 2 && importer.maxTextureSize == 1024 &&
                importer.textureCompression == TextureImporterCompression.Compressed && importer.compressionQuality == 70 &&
                android.overridden && android.maxTextureSize == 1024 && android.format == TextureImporterFormat.ASTC_6x6 && android.compressionQuality == 70)
                return;
            importer.textureType = wantedType;
            importer.sRGBTexture = !normal;
            importer.alphaSource = TextureImporterAlphaSource.None;
            importer.isReadable = false;
            importer.mipmapEnabled = true;
            importer.streamingMipmaps = true;
            importer.wrapMode = TextureWrapMode.Repeat;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = 2;
            importer.maxTextureSize = 1024;
            importer.textureCompression = TextureImporterCompression.Compressed;
            importer.compressionQuality = 70;
            android.name = "Android";
            android.overridden = true;
            android.maxTextureSize = 1024;
            android.format = TextureImporterFormat.ASTC_6x6;
            android.compressionQuality = 70;
            importer.SetPlatformTextureSettings(android);
            importer.SaveAndReimport();
        }

        static void CreateMaterial(string name, string surface, Shader shader, Color tint,
            float normal, float smoothness, float specular, float tileScale, float saturation = 1f)
        {
            string path = Root + "/" + name + ".mat";
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null && material.shader != shader)
                throw new InvalidOperationException("Refusing to overwrite an unrelated material: " + path);
            bool created = material == null;
            if (created) material = new Material(shader) { name = "Aaris " + name };
            material.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Textures + "/" + surface + "_diff_1k.jpg"));
            material.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Textures + "/" + surface + "_nor_gl_1k.png"));
            material.SetTextureScale("_BaseMap", Vector2.one * tileScale);
            material.SetColor("_BaseColor", tint);
            material.SetFloat("_BumpScale", normal);
            material.SetFloat("_Smoothness", smoothness);
            material.SetFloat("_SpecularStrength", specular);
            material.SetFloat("_AmbientFloor", .09f);
            material.SetFloat("_AlbedoSaturation", saturation);
            // New materials stay disabled until the native UV/HLOD census passes.
            // Preserve the explicit audited opt-in on subsequent material preparation.
            float weathering = name == "Wall" && !created ? material.GetFloat("_BaseWeathering") : 0f;
            if (weathering != 0f && weathering != .18f)
                throw new InvalidOperationException("Unreviewed architecture base weathering strength: " + weathering);
            material.SetFloat("_BaseWeathering", weathering);
            material.enableInstancing = true;
            material.doubleSidedGI = false;
            if (created) AssetDatabase.CreateAsset(material, path);
            else EditorUtility.SetDirty(material);
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}
#endif
