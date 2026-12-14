using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    // One static UI mesh. The opening motion scales its RectTransform only.
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class AarisVictoryCrest : MaskableGraphic
    {
        // Graphic otherwise selects its legacy Mesh overload on Unity 6.
        private AarisVictoryCrest() { useLegacyMeshGeneration = false; }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Color32 gold = new Color32(255, 191, 58, 255);
            Color32 light = new Color32(255, 235, 159, 255);
            Color32 amber = new Color32(222, 119, 25, 255);
            Color32 dim = new Color32(255, 178, 53, 20);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 inner, Color32 outer)
                {
                    int n = mesh.currentVertCount;
                    void Add(Vector2 v, Color32 tint) =>
                        mesh.AddVert(new Vector3(v.x * sign, v.y), tint, Vector2.zero);
                    Add(a, inner); Add(b, inner); Add(c, outer); Add(d, outer);
                    mesh.AddTriangle(n, n + 1, n + 2);
                    mesh.AddTriangle(n + 2, n + 3, n);
                }
                // The centre gem, three crown points and bevelled foot.
                Quad(new(0, 30), new(0, -9), new(14, -9), new(13, 7), light, gold);
                Quad(new(12, 3), new(10, -9), new(25, -9), new(32, 18), gold, light);
                Quad(new(0, -13), new(0, -19), new(23, -19), new(25, -13), gold, amber);
                Quad(new(0, 10), new(0, -4), new(5, 3), new(5, 3), amber, gold);
                for (int stripe = 0; stripe < 3; stripe++)
                {
                    float x = 45f - stripe * 4f, y = 10f - stripe * 10f;
                    float length = 75f - stripe * 18f;
                    Quad(new(x, y), new(x - 3f, y - 7f), new(x + length - 14f, y + 1f),
                        new(x + length, y + 6f), light, gold);
                }
                Quad(new(132, 12), new(122, 8), new(330, 14), new(333, 15), gold, dim);
                Quad(new(110, 2), new(100, -1), new(260, 3), new(263, 4), amber, dim);
            }
        }
    }
}
