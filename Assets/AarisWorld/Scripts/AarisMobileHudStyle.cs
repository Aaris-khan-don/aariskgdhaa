using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    internal static class AarisMobileHudStyle
    {
        internal enum Icon
        {
            Aim, Reload, Medkit, Shield, Grenade, Bag, Drop, Pick, Swap, Steering,
            Bike, Exit, Gas, Brake, Left, Right, Fist, Helmet, Vest, Ammo, Rifle,
            Compact, Sniper, Shotgun, Pistol, Marksman, Close, ClearPin, Empty,
            Crate, Control, Plate, Compass, Fire
        }

        internal static readonly Color Warm = new Color(1f, .76f, .47f);
        internal static readonly Color Cool = new Color(.66f, .91f, 1f);
        internal static readonly Color Mint = new Color(.70f, 1f, .87f);
        internal static readonly Color Danger = new Color(1f, .65f, .59f);
        internal static readonly Color Inactive = new Color(.73f, .81f, .86f, .84f);
        private static readonly Vector2 Center = new Vector2(.5f, .5f);
        private static readonly Sprite[] Icons = new Sprite[(int)Icon.Fire + 1];
        private static Font font;

#if UNITY_EDITOR
        // Dedicated captures still exercise the diagnostic overlays and their geometry.
        internal static readonly bool DetailedHud =
            !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("AARIS_TACTICAL_QA_DIR")) &&
            System.Environment.GetEnvironmentVariable("AARIS_COMPACT_HUD_QA") != "1";
        // Editor QA injects an actual pixel inset into the production anchors.
        internal static Rect? SafeAreaOverride;
#else
        internal static readonly bool DetailedHud = false;
#endif
        internal static Rect SafeArea
        {
            get
            {
#if UNITY_EDITOR
                if (SafeAreaOverride.HasValue) return SafeAreaOverride.Value;
#endif
                return Screen.safeArea;
            }
        }

        internal static Sprite SpriteFor(Icon icon)
        {
            if (Icons[(int)icon] != null) return Icons[(int)icon];
            const int cell = 96, columns = 8, rows = 5;
            var atlas = Resources.Load<Texture2D>("AarisActionIcons");
            if (atlas == null || atlas.width != columns * cell || atlas.height != rows * cell)
            {
                Debug.LogError("Aaris action icon atlas is missing or incorrectly imported.");
                return AarisHudGlyphs.Ring;
            }

            for (int i = 0; i < Icons.Length; i++)
            {
                var rect = new Rect(i % columns * cell, (rows - 1 - i / columns) * cell, cell, cell);
                var border = i == (int)Icon.Plate ? new Vector4(21f, 21f, 21f, 21f) : Vector4.zero;
                Icons[i] = Sprite.Create(atlas, rect, Center, 100f, 0,
                    SpriteMeshType.FullRect, border);
            }
            return Icons[(int)icon];
        }

        internal static Sprite Weapon(AarisWeaponSpec spec)
        {
            if (spec == null) return SpriteFor(Icon.Empty);
            switch (spec.category)
            {
                case "SMG": return SpriteFor(Icon.Compact);
                case "Sniper": return SpriteFor(Icon.Sniper);
                case "Shotgun": return SpriteFor(Icon.Shotgun);
                case "Pistol": return SpriteFor(Icon.Pistol);
                case "DMR": return SpriteFor(Icon.Marksman);
                default: return SpriteFor(Icon.Rifle);
            }
        }

        internal static Icon Supply(AarisSupplyKind kind)
        {
            switch (kind)
            {
                case AarisSupplyKind.Helmet: return Icon.Helmet;
                case AarisSupplyKind.VestKit: return Icon.Vest;
                case AarisSupplyKind.Backpack: return Icon.Bag;
                case AarisSupplyKind.GlooCanister: return Icon.Shield;
                case AarisSupplyKind.FragPickup: return Icon.Grenade;
                case AarisSupplyKind.Ammo: return Icon.Ammo;
                default: return Icon.Medkit;
            }
        }

        internal static RectTransform Place(Transform parent, string name, Vector2 anchor,
            Vector2 offset, Vector2 size)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = anchor;
            rect.anchoredPosition = offset;
            rect.sizeDelta = size;
            return rect;
        }

        internal static Image Graphic(Transform parent, string name, Vector2 anchor, Vector2 offset,
            Vector2 size, Sprite sprite, Color color)
        {
            var image = Place(parent, name, anchor, offset, size).gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        internal static Image Symbol(Transform parent, Sprite sprite, Vector2 offset, Vector2 size, Color color)
        {
            var glyph = Graphic(parent, "Symbol", Center, offset, size, sprite, color);
            glyph.preserveAspect = true;
            return glyph;
        }

        internal static Image Backing(Transform parent, string name, Vector2 anchor, Vector2 offset,
            Vector2 size, bool plate, Color tint)
        {
            var fill = Graphic(parent, name, anchor, offset, size,
                SpriteFor(plate ? Icon.Plate : Icon.Control), tint);
            if (plate) fill.type = Image.Type.Sliced;
            fill.raycastTarget = true;
            return fill;
        }

        internal static Button BindButton(Image fill, UnityAction action)
        {
            var button = fill.gameObject.AddComponent<Button>();
            button.targetGraphic = fill;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            var colors = button.colors;
            colors.highlightedColor = Color.white;
            colors.selectedColor = Color.white;
            colors.pressedColor = new Color(.81f, .88f, .94f);
            colors.disabledColor = new Color(.70f, .75f, .79f, .61f);
            button.colors = colors;
            if (action != null) button.onClick.AddListener(action);
            return button;
        }

        internal static Text Number(Transform parent, string name, Vector2 offset, Vector2 size,
            int fontSize, TextAnchor alignment = TextAnchor.MiddleCenter)
        {
            if (font == null)
            {
                font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (font != null)
                    font.RequestCharactersInTexture("0123456789/–+%", 16, FontStyle.Bold);
            }

            var number = Place(parent, name, Center, offset, size).gameObject.AddComponent<Text>();
            number.font = font;
            number.fontStyle = FontStyle.Bold;
            number.fontSize = fontSize;
            number.alignment = alignment;
            number.color = Color.white;
            number.raycastTarget = false;
            return number;
        }
    }
}
