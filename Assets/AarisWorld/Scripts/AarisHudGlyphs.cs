using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>
    /// Original offline, white silhouette glyphs in the style of a mobile
    /// battle HUD. The shipped atlas is baked from the antialiased strokes below.
    /// Made of antialiased vector strokes in normalized 0..1 coordinates.
    /// </summary>
    public static class AarisHudGlyphs
    {
        internal enum Glyph { Fire, Jump, Crouch, Prone, Sprint, Kill }
        private const int Size = 128;
        private const int Columns = 3;
        private const int RingIndex = 6, KnobIndex = 7, ChevronIndex = 8;
        private static readonly Sprite[] Sprites = new Sprite[ChevronIndex + 1];
        private static readonly Color Outline = new Color(0.94f, 0.94f, 0.94f, 0.88f);
        private static readonly Color Disc = new Color(0.13f, 0.13f, 0.13f, 0.48f);

        // Resources holds the Shader asset in the Android player build. Shader.Find
        // by name alone can return null after shader variant stripping on mobile.
        // One shared material is assigned once per HUD canvas, never per frame.
        private static Material overlayMaterial;
        private static bool overlayChecked;
        private static Sprite optic;
        // One measured cold atlas construction, not a per-pixel/per-frame timer.
        // -1 means the HUD atlas has not yet been generated this play session.
        internal static float AtlasBuildMs { get; private set; } = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetAtlasTiming() { AtlasBuildMs = -1f; }

        internal static void ApplyCanvasShader(Transform canvasRoot)
        {
            if (canvasRoot == null) return;
            if (!overlayChecked)
            {
                overlayChecked = true;
                Shader shader = Resources.Load<Shader>("AarisHUDOverlay");
                if (shader != null && shader.isSupported)
                {
                    overlayMaterial = new Material(shader)
                    {
                        name = "Aaris Android Overlay (shared)",
                        hideFlags = HideFlags.DontSave
                    };
                }
                else
                {
                    Debug.LogError("Aaris UI: build-retained AarisHUDOverlay shader unavailable or unsupported.");
                }
            }
            if (overlayMaterial == null) return;
            foreach (Graphic graphic in canvasRoot.GetComponentsInChildren<Graphic>(true))
                if (graphic != null) graphic.material = overlayMaterial;
        }

        internal static Sprite Ring => GetSprite(RingIndex);
        internal static Sprite Optic
        {
            get
            {
                if (optic != null) return optic;
                var texture = Resources.Load<Texture2D>("AarisOpticRim");
                optic = texture != null ? Sprite.Create(texture,
                    new Rect(0f, 0f, texture.width, texture.height),
                    new Vector2(.5f, .5f), 100f, 0, SpriteMeshType.FullRect) : Ring;
                return optic;
            }
        }

        internal static Sprite Knob => GetSprite(KnobIndex);
        internal static Sprite VehicleChevrons => GetSprite(ChevronIndex);
        internal static Sprite Get(Glyph glyph) => GetSprite((int)glyph);

        private static Sprite GetSprite(int index)
        {
            if (Sprites[index] == null) BuildAtlas();
            return Sprites[index];
        }

        // Strictly conservative bounds around the authored antialiased
        // lines/circles (including their 0.008 SDF transition). The original
        // math runs unchanged INSIDE each envelope; outside, every primitive
        // has exactly zero alpha. On slow Android startup this avoids most
        // expensive Vector2 lengths in transparent glyph pixels without
        // changing a single opaque or edge pixel, atlas resolution or style.
        private static bool OutsideGlyphInk(Glyph glyph, Vector2 p)
        {
            switch (glyph)
            {
                case Glyph.Fire:
                    return p.x < .15f || p.x > .83f || p.y < .15f || p.y > .82f;
                case Glyph.Jump:
                    return p.x < .18f || p.x > .84f || p.y < .19f || p.y > .95f;
                case Glyph.Crouch:
                    return p.x < .19f || p.x > .88f || p.y < .18f || p.y > .84f;
                case Glyph.Prone:
                    return p.x < .06f || p.x > .94f || p.y < .20f || p.y > .63f;
                case Glyph.Sprint:
                    return p.x < .12f || p.x > .88f || p.y < .18f || p.y > .90f;
                case Glyph.Kill:
                    return p.x < .10f || p.x > .90f || p.y < .10f || p.y > .91f;
                default:
                    return false;
            }
        }

        private static float Circle(Vector2 p, float x, float y, float radius)
        {
            float distance = (p - new Vector2(x, y)).magnitude - radius;
            return Mathf.Clamp01(0.5f - distance / 0.016f);
        }

        private static float Line(Vector2 p, float ax, float ay, float bx, float by, float width)
        {
            Vector2 a = new Vector2(ax, ay);
            Vector2 b = new Vector2(bx, by);
            Vector2 ba = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ba) / Mathf.Max(0.0001f, ba.sqrMagnitude));
            return Mathf.Clamp01(0.5f - ((p - (a + ba * t)).magnitude - width * 0.5f) / 0.016f);
        }

        private static float Human(Glyph id, Vector2 p)
        {
            if (OutsideGlyphInk(id, p)) return 0f;
            float a = 0f;
            if (id == Glyph.Sprint)
            {
                a = Mathf.Max(a, Circle(p, .64f, .80f, .081f));
                a = Mathf.Max(a, Line(p, .59f,.71f, .49f,.52f, .104f));
                a = Mathf.Max(a, Line(p, .52f,.64f, .35f,.56f, .082f));
                a = Mathf.Max(a, Line(p, .35f,.56f, .26f,.68f, .074f));
                a = Mathf.Max(a, Line(p, .55f,.65f, .70f,.53f, .071f));
                a = Mathf.Max(a, Line(p, .49f,.52f, .31f,.38f, .09f));
                a = Mathf.Max(a, Line(p, .31f,.38f, .18f,.23f, .078f));
                a = Mathf.Max(a, Line(p, .49f,.51f, .64f,.31f, .094f));
                a = Mathf.Max(a, Line(p, .64f,.31f, .82f,.25f, .079f));
            }
            else if (id == Glyph.Jump)
            {
                a = Mathf.Max(a, Circle(p, .55f,.78f,.08f));
                a = Mathf.Max(a, Line(p,.55f,.67f,.50f,.45f,.098f));
                a = Mathf.Max(a, Line(p,.54f,.63f,.32f,.72f,.071f));
                a = Mathf.Max(a, Line(p,.32f,.72f,.24f,.87f,.071f));
                a = Mathf.Max(a, Line(p,.55f,.62f,.72f,.79f,.073f));
                a = Mathf.Max(a, Line(p,.72f,.79f,.73f,.89f,.068f));
                a = Mathf.Max(a, Line(p,.50f,.45f,.35f,.32f,.091f));
                a = Mathf.Max(a, Line(p,.35f,.32f,.24f,.25f,.083f));
                a = Mathf.Max(a, Line(p,.50f,.45f,.67f,.33f,.097f));
                a = Mathf.Max(a, Line(p,.67f,.33f,.78f,.44f,.079f));
            }
            else if (id == Glyph.Crouch)
            {
                a = Mathf.Max(a, Circle(p,.69f,.73f,.085f));
                a = Mathf.Max(a, Line(p,.65f,.64f,.49f,.48f,.11f));
                a = Mathf.Max(a, Line(p,.55f,.57f,.71f,.43f,.076f));
                a = Mathf.Max(a, Line(p,.71f,.43f,.82f,.43f,.07f));
                a = Mathf.Max(a, Line(p,.50f,.48f,.35f,.30f,.108f));
                a = Mathf.Max(a, Line(p,.35f,.30f,.57f,.29f,.095f));
                a = Mathf.Max(a, Line(p,.51f,.47f,.67f,.33f,.084f));
                a = Mathf.Max(a, Line(p,.67f,.33f,.79f,.24f,.081f));
                a = Mathf.Max(a, Line(p,.22f,.22f,.83f,.22f,.019f));
            }
            else if (id == Glyph.Prone)
            {
                a = Mathf.Max(a, Circle(p,.83f,.54f,.07f));
                a = Mathf.Max(a, Line(p,.74f,.48f,.42f,.44f,.15f));
                a = Mathf.Max(a, Line(p,.42f,.43f,.19f,.40f,.105f));
                a = Mathf.Max(a, Line(p,.21f,.39f,.12f,.34f,.067f));
                a = Mathf.Max(a, Line(p,.73f,.46f,.66f,.30f,.08f));
                a = Mathf.Max(a, Line(p,.66f,.30f,.79f,.26f,.075f));
                a = Mathf.Max(a, Line(p,.51f,.42f,.34f,.27f,.072f));
                a = Mathf.Max(a, Line(p,.34f,.27f,.16f,.28f,.07f));
                a = Mathf.Max(a, Line(p,.10f,.23f,.91f,.23f,.018f));
            }
            return a;
        }

        private static float Fire(Vector2 p)
        {
            if (OutsideGlyphInk(Glyph.Fire, p)) return 0f;
            // Angled cartridge with speed lines, clearly distinct from the
            // limb/stance glyphs. Fire becomes unarmed melee via game state.
            float a = 0f;
            a = Mathf.Max(a, Line(p,.32f,.31f,.72f,.71f,.125f));
            a = Mathf.Max(a, Circle(p,.73f,.72f,.077f));
            a = Mathf.Max(a, Line(p,.24f,.22f,.39f,.37f,.09f));
            a = Mathf.Max(a, Line(p,.19f,.53f,.37f,.53f,.035f));
            a = Mathf.Max(a, Line(p,.26f,.68f,.40f,.58f,.035f));
            a = Mathf.Max(a, Line(p,.48f,.24f,.54f,.39f,.035f));
            return a;
        }

        // Font-independent skull and crossed-bones confirmation. Keeping this
        // in the existing HUD atlas avoids emoji coverage differences on
        // Android and introduces no downloaded texture or per-kill allocation.
        private static float Kill(Vector2 p)
        {
            if (OutsideGlyphInk(Glyph.Kill, p)) return 0f;
            float bones = Mathf.Max(
                Line(p, .18f, .18f, .82f, .46f, .075f),
                Line(p, .18f, .46f, .82f, .18f, .075f));
            bones = Mathf.Max(bones, Circle(p, .16f, .17f, .052f));
            bones = Mathf.Max(bones, Circle(p, .84f, .47f, .052f));
            bones = Mathf.Max(bones, Circle(p, .16f, .47f, .052f));
            bones = Mathf.Max(bones, Circle(p, .84f, .17f, .052f));

            float skull = Circle(p, .50f, .64f, .255f);
            skull = Mathf.Max(skull, Line(p, .35f, .58f, .35f, .35f, .15f));
            skull = Mathf.Max(skull, Line(p, .50f, .58f, .50f, .33f, .15f));
            skull = Mathf.Max(skull, Line(p, .65f, .58f, .65f, .35f, .15f));
            float holes = Mathf.Max(Circle(p, .41f, .66f, .065f),
                Circle(p, .59f, .66f, .065f));
            holes = Mathf.Max(holes, Circle(p, .50f, .54f, .037f));
            skull *= 1f - holes;
            return Mathf.Max(bones, skull);
        }

        private static void WriteVehicleChevrons(Color32[] pixels, int offset, int stride)
        {
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float nx = (x + .5f) / Size;
                    float ny = (y + .5f) / Size;
                    // Match the original 128px driving glyph exactly.
                    float top = Mathf.Abs((ny - .57f) + Mathf.Abs(nx - .5f) * .88f);
                    float lower = Mathf.Abs((ny - .34f) + Mathf.Abs(nx - .5f) * .88f);
                    float distance = Mathf.Min(top, lower);
                    float coverage = Mathf.Clamp01((.070f - distance) * Size / 1.5f);
                    if (nx < .20f || nx > .80f) coverage = 0f;
                    pixels[offset + y * stride + x] = new Color32(255, 255, 255,
                        (byte)Mathf.RoundToInt(255f * coverage));
                }
        }

        private static void BuildAtlas()
        {
            double startedAt = Time.realtimeSinceStartupAsDouble;
            const int width = Size * Columns, height = Size * 3;
            var texture = Resources.Load<Texture2D>("AarisHudAtlas");
            if (texture == null || texture.width != width || texture.height != height)
                texture = RasterizeAtlas(width, height, false);
            for (int i = 0; i < Sprites.Length; i++)
                Sprites[i] = Sprite.Create(texture,
                    new Rect(i % Columns * Size, i / Columns * Size, Size, Size),
                    Vector2.one * 0.5f, 100f, 0,
                    i == ChevronIndex ? SpriteMeshType.Tight : SpriteMeshType.FullRect);
            AtlasBuildMs = (float)((Time.realtimeSinceStartupAsDouble - startedAt) * 1000d);
        }

        private static Texture2D RasterizeAtlas(int width, int height, bool keepReadable)
        {
            var pixels = new Color32[width * height];
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "Aaris HUD Atlas",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (int i = 0; i < ChevronIndex; i++)
            {
                int left = i % Columns * Size, bottom = i / Columns * Size;
                // Leave a transparent gutter between sprites for bilinear filtering.
                for (int y = 1; y < Size - 1; y++)
                    for (int x = 1; x < Size - 1; x++)
                    {
                        var point = new Vector2((x + 0.5f) / Size, (y + 0.5f) / Size);
                        Color color;
                        if (i < RingIndex)
                        {
                            float alpha = i == (int)Glyph.Fire ? Fire(point) :
                                i == (int)Glyph.Kill ? Kill(point) :
                                Human((Glyph)i, point);
                            color = new Color(1f, 1f, 1f, alpha);
                        }
                        else
                        {
                            float distance = (point - Vector2.one * 0.5f).magnitude;
                            float rim = Mathf.SmoothStep(0f, 1f, (distance - 0.452f) * 32f);
                            color = i == RingIndex ? Color.Lerp(Disc, Outline, rim) : Outline;
                            color.a *= Mathf.Clamp01((0.49f - distance) * Size / 1.5f);
                        }
                        pixels[(bottom + y) * width + left + x] = color;
                    }
            }
            int chevronOffset = ChevronIndex / Columns * Size * width +
                ChevronIndex % Columns * Size;
            WriteVehicleChevrons(pixels, chevronOffset, width);
            texture.SetPixels32(pixels);
            if (keepReadable) texture.Apply(false, false);
            else texture.Apply(false, true);
            return texture;
        }

#if UNITY_EDITOR
        public static Texture2D RasterizeForEditor() =>
            RasterizeAtlas(Size * Columns, Size * 3, true);
#endif
    }
}
