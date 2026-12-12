using System.Collections;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Three local colourways for the existing fitted outfit. The mesh, skinning,
    /// normal map and finish map stay shared; an outfit switch only assigns one
    /// prewarmed shared material. No renderer.material or property blocks.
    /// </summary>
    internal static class AarisWardrobe
    {
        private const string PreferenceKey = "aaris.wardrobe.colourway.v1";
        private const int Count = 3;
        private static readonly Material[] finishes = new Material[Count];
        private static readonly Texture2D[] atlases = new Texture2D[Count];
        private static int selected = -1;
        private static bool dirty;
        private static readonly int BaseMap = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        internal static int SelectedIndex
        {
            get
            {
                if (selected < 0) selected = Mathf.Clamp(PlayerPrefs.GetInt(PreferenceKey, 0), 0, Count - 1);
                return selected;
            }
        }

        internal static string Name(int index) => index == 1 ? "DUNE" : index == 2 ? "FROST" : "MIDNIGHT";

        internal static Color Swatch(int index) => index == 1
            ? new Color(.68f, .53f, .33f) : index == 2
            ? new Color(.73f, .83f, .85f) : new Color(.19f, .27f, .40f);

        internal static void Select(int index)
        {
            int next = Mathf.Clamp(index, 0, Count - 1);
            if (next == SelectedIndex) return;
            selected = next;
            PlayerPrefs.SetInt(PreferenceKey, selected);
            dirty = true;
        }

        internal static void Save()
        {
            if (!dirty) return;
            PlayerPrefs.Save();
            dirty = false;
        }

        internal static IEnumerator Prewarm()
        {
            ResourceRequest request = Resources.LoadAsync<Material>(
                "AarisCharacters/Primary/TacticalSoldier/Vanguard/AarisVanguardCoat");
            request.priority = -1;
            yield return request;
            Material source = request.asset as Material;
            if (source == null) yield break;
            finishes[0] = source;
            for (int index = 1; index < Count; index++)
            {
                yield return null;
                EnsureFinish(source, index);
            }
        }

        internal static Material Finish(Material source)
        {
            if (source == null) return null;
            int index = SelectedIndex;
            if (index == 0) return source;
            return EnsureFinish(source, index);
        }

        private static Material EnsureFinish(Material source, int index)
        {
            if (finishes[index] != null) return finishes[index];
            if (!source.HasProperty(BaseMap)) return source;
            // Match the existing eight 64px atlas cells exactly. All colourways
            // preserve its leather, trim, cloth weave and existing metal/normal
            // UV layout. At most two 256x128 textures are made during preparation.
            Color[] palette = index == 1
                ? new[] { new Color(.58f,.43f,.27f), new Color(.12f,.13f,.14f),
                    new Color(.66f,.68f,.65f), new Color(.16f,.45f,.44f),
                    new Color(.39f,.29f,.20f), new Color(.61f,.43f,.20f),
                    new Color(.80f,.70f,.52f), new Color(.14f,.11f,.09f) }
                : new[] { new Color(.72f,.81f,.82f), new Color(.13f,.18f,.22f),
                    new Color(.78f,.84f,.86f), new Color(.21f,.56f,.59f),
                    new Color(.42f,.55f,.61f), new Color(.64f,.58f,.39f),
                    new Color(.86f,.90f,.88f), new Color(.10f,.14f,.17f) };
            var pixels = new Color32[256 * 128];
            for (int y = 0; y < 128; y++)
                for (int x = 0; x < 256; x++)
                {
                    int cell = (y / 64) * 4 + x / 64;
                    float weave = cell == 2 || cell == 5 ? 1f :
                        1f + (((x + y) & 1) == 0 ? .024f : -.024f);
                    Color colour = palette[cell] * weave;
                    colour.a = 1f;
                    pixels[y * 256 + x] = colour;
                }
            var atlas = new Texture2D(256, 128, TextureFormat.RGBA32, true, false)
            {
                name = "Aaris wardrobe " + Name(index),
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 1
            };
            atlas.SetPixels32(pixels);
            atlas.Apply(true, true);
            var finish = new Material(source) { name = atlas.name };
            finish.SetTexture(BaseMap, atlas);
            if (finish.HasProperty(BaseColor)) finish.SetColor(BaseColor, Color.white);
            atlases[index] = atlas;
            finishes[index] = finish;
            return finish;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            for (int index = 1; index < Count; index++)
            {
                if (finishes[index] != null) Object.Destroy(finishes[index]);
                if (atlases[index] != null) Object.Destroy(atlases[index]);
                finishes[index] = null;
                atlases[index] = null;
            }
            finishes[0] = null;
            selected = -1;
            dirty = false;
        }
    }
}
