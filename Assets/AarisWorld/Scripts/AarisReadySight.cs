using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    // The large ADS housing loses its hairline when reduced to hip-fire size.
    // Four open arcs keep the moving spread strokes and the sight centre clear.
    // Use the same white UI texture as the strokes, without an extra material.
    internal sealed class AarisReadySight : Image
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect area = GetPixelAdjustedRect();
            float radius = Mathf.Min(area.width, area.height) * .5f - 2f;
            if (radius <= 2f) return;
            Color32 edge = new Color32(7, 20, 29, 229);
            for (int arc = 0; arc < 4; arc++)
            {
                const int segments = 10;
                for (int i = 0; i <= segments; i++)
                {
                    float angle = (arc * 90f + 18f + i * (54f / segments)) * Mathf.Deg2Rad;
                    Vector2 radial = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                    int index = mesh.currentVertCount;
                    mesh.AddVert(area.center + radial * (radius - 1.85f), edge, Vector2.zero);
                    mesh.AddVert(area.center + radial * (radius - .75f), edge, Vector2.zero);
                    mesh.AddVert(area.center + radial * (radius - .75f), color, Vector2.zero);
                    mesh.AddVert(area.center + radial * (radius + .75f), color, Vector2.zero);
                    mesh.AddVert(area.center + radial * (radius + .75f), edge, Vector2.zero);
                    mesh.AddVert(area.center + radial * (radius + 1.85f), edge, Vector2.zero);
                    if (i == 0) continue;
                    for (int j = index; j < index + 6; j += 2)
                    {
                        mesh.AddTriangle(j - 6, j, j - 5);
                        mesh.AddTriangle(j - 5, j, j + 1);
                    }
                }
            }
        }
    }
}
