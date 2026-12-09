using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class AarisMapZoneGraphic : MaskableGraphic
    {
        internal static readonly Color32 Blue = new Color32(68, 191, 255, 255);
        internal static readonly Color32 White = new Color32(255, 250, 231, 255);
        private static readonly Vector2[] Circle = BuildCircle();
        private Vector3 current, forecast;
        internal bool CircularViewport { get; set; }

        // Both centres and radii are already in the same units as the map
        // vertices. A zero radius represents a missing zone, including reset.
        internal void SetZones(Vector3 blue, Vector3 white)
        {
            if ((current - blue).sqrMagnitude < .04f && (forecast - white).sqrMagnitude < .04f &&
                (current.z > 0f) == (blue.z > 0f) && (forecast.z > 0f) == (white.z > 0f))
                return;
            current = blue;
            forecast = white;
            SetVerticesDirty();
        }

        private static Vector2[] BuildCircle()
        {
            var points = new Vector2[129];
            for (int i = 0; i < points.Length; i++)
            {
                float angle = i * (Mathf.PI * 2f / (points.Length - 1));
                points[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }
            return points;
        }

        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            // Draw the boundary above the forecast if the last shrinking
            // ring briefly approaches it. Full-map clipping is via RectMask2D.
            DrawRing(vertices, forecast, White);
            DrawRing(vertices, current, Blue);
        }

        private void DrawRing(VertexHelper vertices, Vector3 zone, Color32 ink)
        {
            if (zone.z <= 0f) return;
            Vector2 center = new Vector2(zone.x, zone.y);
            const float halfWidth = 1.15f;
            float viewport = rectTransform.rect.width * .5f - halfWidth;
            if (CircularViewport &&
                (center.magnitude - zone.z > viewport || zone.z - center.magnitude > viewport))
                return;

            Vector2 start = center + Circle[0] * zone.z;
            for (int i = 1; i < Circle.Length; i++)
            {
                Vector2 end = center + Circle[i] * zone.z;
                Vector2 a = start, b = end;
                start = end;
                if (CircularViewport && !ClipToLens(ref a, ref b, viewport)) continue;
                Vector2 segment = b - a;
                if (segment.sqrMagnitude < .0001f) continue;
                Vector2 normal = new Vector2(-segment.y, segment.x).normalized * halfWidth;
                int index = vertices.currentVertCount;
                vertices.AddVert(a - normal, ink, Vector2.zero);
                vertices.AddVert(a + normal, ink, Vector2.zero);
                vertices.AddVert(b + normal, ink, Vector2.zero);
                vertices.AddVert(b - normal, ink, Vector2.zero);
                vertices.AddTriangle(index, index + 1, index + 2);
                vertices.AddTriangle(index, index + 2, index + 3);
            }
        }

        internal static bool ClipToLens(ref Vector2 a, ref Vector2 b, float radius)
        {
            float radiusSquared = radius * radius;
            if (a.sqrMagnitude <= radiusSquared && b.sqrMagnitude <= radiusSquared) return true;
            Vector2 segment = b - a;
            float lengthSquared = segment.sqrMagnitude;
            if (lengthSquared <= .0001f) return false;
            float closest = -Vector2.Dot(a, segment) / lengthSquared;
            float margin = radiusSquared - (a + closest * segment).sqrMagnitude;
            if (margin <= 0f) return false;
            float offset = Mathf.Sqrt(margin / lengthSquared);
            float from = Mathf.Max(0f, closest - offset);
            float to = Mathf.Min(1f, closest + offset);
            if (from >= to) return false;
            b = a + to * segment;
            a += from * segment;
            return true;
        }
    }
}
