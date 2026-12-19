using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    // One static mesh per control. Vectors keep the emblem, cut corners
    // and chevrons sharp without depending on a particular font's glyphs.
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class AarisLobbyGraphic : MaskableGraphic
    {
        internal enum Art { Insignia, Wardrobe, Previous, Next, Start }
        internal Art Shape;
        private static readonly Color32 Gold = new Color32(255, 192, 51, 255);
        private static readonly Color32 Sun = new Color32(255, 223, 106, 255);
        private static readonly Color32 Ink = new Color32(14, 23, 32, 255);
        private static readonly Color32 Glass = new Color32(9, 20, 31, 220);

        private AarisLobbyGraphic() { useLegacyMeshGeneration = false; }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect r = rectTransform.rect;

            void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 low, Color32 high)
            {
                int n = mesh.currentVertCount;
                mesh.AddVert(a, low, Vector2.zero);
                mesh.AddVert(b, low, Vector2.zero);
                mesh.AddVert(c, high, Vector2.zero);
                mesh.AddVert(d, high, Vector2.zero);
                mesh.AddTriangle(n, n + 1, n + 2);
                mesh.AddTriangle(n + 2, n + 3, n);
            }

            void Stripe(float x, float y, float width, float height, float lean, Color32 low, Color32 high)
            {
                Quad(new(x, y), new(x + width, y), new(x + width + lean, y + height),
                    new(x + lean, y + height), low, high);
            }

            void Chevron(float x, float sign, float h, float w, Color32 ink)
            {
                float edge = x - sign * h * .6f;
                float inset = w * sign;
                Quad(new(edge, -h), new(edge + inset, -h), new(x + inset, 0), new(x, 0), ink, ink);
                Quad(new(x, 0), new(x + inset, 0), new(edge + inset, h), new(edge, h), ink, ink);
            }

            switch (Shape)
            {
                case Art.Insignia:
                    // A split delta wing. The centre cut echoes the runway.
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Quad(new(0, -14), new(14 * side, -21), new(0, 5), new(0, 5), Gold, Sun);
                        Quad(new(9 * side, 2), new(20 * side, -19), new(29 * side, -23),
                            new(0, 27), Gold, Sun);
                        Quad(new(16 * side, 7), new(19 * side, 1), new(32 * side, 4),
                            new(40 * side, 14), Gold, Sun);
                    }
                    break;
                case Art.Start:
                    Stripe(r.xMin + 3, r.yMin - 5, r.width - 15, r.height, 12, Ink, Ink);
                    Stripe(r.xMin, r.yMin, r.width - 12, r.height, 12, new Color32(255, 157, 18, 255), Sun);
                    Stripe(r.xMin + 12, r.yMax - 2, r.width - 12, 2, 0, Sun, Color.white);
                    Stripe(r.xMin - 10, r.yMin, 5, r.height, 12, Gold, Sun);
                    Chevron(78, 1, 14, 7, Ink);
                    Chevron(92, 1, 14, 7, Ink);
                    break;
                case Art.Wardrobe:
                    Stripe(r.xMin, r.yMin, r.width, r.height, 0, Glass, Glass);
                    Stripe(r.xMin, r.yMax - 2, r.width, 2, 0, Gold, Gold);
                    break;
                default:
                    bool next = Shape == Art.Next;
                    Stripe(r.xMin, r.yMin, r.width, r.height, 0, Glass, new Color32(38, 54, 69, 234));
                    Chevron(next ? 2 : -2, next ? 1 : -1, 15, 6, Color.white);
                    break;
            }
        }
    }
}
