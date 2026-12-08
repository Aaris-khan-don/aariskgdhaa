using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>Player-centred terrain relief on a single UI mesh and texture.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class AarisTacticalMinimap : MaskableGraphic
    {
        internal const float ViewMetres = 120f;
        private const int TextureSide = 160;
        private const int RimSegments = 32;
        private const float SeaLevel = -38.07552f;
        private static readonly Vector2[] Rim = CreateRim();
        private static readonly Color32 Water = new Color32(19, 34, 51, 255);
        private Texture2D terrainMap;
        private Vector2 origin, extent, viewCenter;
        private Vector2 viewRight = Vector2.right * ViewMetres;
        private Vector2 viewUp = Vector2.up * ViewMetres;
        private float heading;

        internal bool HasTerrain => terrainMap != null;
        public override Texture mainTexture => terrainMap != null ? terrainMap : Texture2D.whiteTexture;

        protected override void Start()
        {
            base.Start();
            StartCoroutine(BuildTerrain());
        }

        private IEnumerator BuildTerrain()
        {
            // Reuse the saved terrain height fields. No render texture,
            // overhead camera, extra world draw or scene polling is needed.
            Terrain[] terrains = Terrain.activeTerrains;
            var bounds = new Rect[terrains.Length];
            var heights = new TerrainData[terrains.Length];
            var elevations = new float[terrains.Length];
            Vector2 min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            for (int i = 0; i < terrains.Length; i++)
            {
                Terrain tile = terrains[i];
                if (tile == null || tile.terrainData == null) continue;
                heights[i] = tile.terrainData;
                Vector3 position = tile.transform.position;
                Vector3 size = heights[i].size;
                elevations[i] = position.y;
                bounds[i] = new Rect(position.x, position.z, size.x, size.z);
                min = Vector2.Min(min, bounds[i].min);
                max = Vector2.Max(max, bounds[i].max);
            }
            if (!(max.x > min.x && max.y > min.y)) yield break;
            // Keep a water border just outside the playable heightfields
            // when the 120m view clips the rectangular world edge.
            origin = min - Vector2.one * ViewMetres;
            extent = max - min + Vector2.one * (ViewMetres * 2f);
            var colors = new Color32[TextureSide * TextureSide];
            float cellX = extent.x / TextureSide, cellZ = extent.y / TextureSide;
            for (int row = 0; row < TextureSide; row++)
            {
                float z = origin.y + (row + .5f) * cellZ;
                for (int column = 0; column < TextureSide; column++)
                {
                    float x = origin.x + (column + .5f) * cellX;
                    Color32 pixel = Water;
                    for (int t = 0; t < heights.Length; t++)
                    {
                        Rect tile = bounds[t];
                        if (heights[t] == null || !tile.Contains(new Vector2(x, z))) continue;
                        float u = (x - tile.xMin) / tile.width, v = (z - tile.yMin) / tile.height;
                        float elevation = elevations[t] + heights[t].GetInterpolatedHeight(u, v);
                        pixel = TerrainInk(elevation);
                        break;
                    }
                    colors[row * TextureSide + column] = pixel;
                }
                // Fixed per-frame work, starting during boarding.
                if ((row & 3) == 3) yield return null;
            }
            var world = FindFirstObjectByType<AarisWeaponLootWorld>();
            AarisCompoundLootPlan plan = world != null ? world.CompoundPlan : null;
            if (plan != null)
                for (int i = 0; i < plan.AuthoredHomeCount; i++)
                {
                    var home = plan.GetHome(i);
                    Vector2 uv = WorldUv(new Vector2(home.Center.x, home.Center.z));
                    int x = Mathf.Clamp((int)(uv.x * TextureSide), 0, TextureSide - 1);
                    int y = Mathf.Clamp((int)(uv.y * TextureSide), 0, TextureSide - 1);
                    colors[y * TextureSide + x] = home.IsPremium
                        ? new Color32(157, 136, 100, 255) : new Color32(125, 126, 108, 255);
                }
            terrainMap = new Texture2D(TextureSide, TextureSide, TextureFormat.RGBA32, false)
            {
                name = "Aaris tactical terrain relief",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            terrainMap.SetPixels32(colors);
            terrainMap.Apply(false, true);
            SetMaterialDirty();
            SetVerticesDirty();
        }

        private static Color32 TerrainInk(float elevation)
        {
            if (elevation <= SeaLevel + .2f) return Water;
            float land = Mathf.Clamp01((elevation - SeaLevel) / 155f);
            int contour = (Mathf.FloorToInt((elevation - SeaLevel) / 12f) & 1) * 6;
            return new Color32((byte)(42 + 65 * land + contour), (byte)(67 + 43 * land + contour),
                (byte)(57 + 36 * land + contour), 255);
        }

        private static Vector2[] CreateRim()
        {
            var result = new Vector2[RimSegments];
            for (int i = 0; i < result.Length; i++)
            {
                float angle = i * (Mathf.PI * 2f / RimSegments);
                result[i] = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
            }
            return result;
        }

        internal void SetView(Vector3 position, float cameraHeading)
        {
            Vector2 center = new Vector2(position.x, position.z);
            if ((center - viewCenter).sqrMagnitude < .06f * .06f &&
                Mathf.Abs(Mathf.DeltaAngle(heading, cameraHeading)) < .15f) return;
            viewCenter = center;
            heading = cameraHeading;
            float angle = heading * Mathf.Deg2Rad;
            viewRight = new Vector2(Mathf.Cos(angle), -Mathf.Sin(angle)) * ViewMetres;
            viewUp = new Vector2(-viewRight.y, viewRight.x);
            if (HasTerrain) SetVerticesDirty();
        }

        private Vector2 WorldUv(Vector2 world) =>
            new Vector2((world.x - origin.x) / extent.x, (world.y - origin.y) / extent.y);

        internal Vector2 ViewWorldPoint(Vector2 local) =>
            viewCenter + viewRight * local.x + viewUp * local.y;

        protected override void OnPopulateMesh(VertexHelper vertices)
        {
            vertices.Clear();
            Rect area = GetPixelAdjustedRect();
            float radius = Mathf.Min(area.width, area.height) * .5f;
            Vector2 center = area.center;
            Color32 tint = HasTerrain ? (Color32)Color.white : Water;
            bool textured = HasTerrain;
            vertices.AddVert(center, tint, textured ? WorldUv(viewCenter) : Vector2.zero);
            for (int i = 0; i < RimSegments; i++)
            {
                Vector2 p = Rim[i];
                Vector2 uv = textured ? WorldUv(ViewWorldPoint(p)) : Vector2.zero;
                vertices.AddVert(center + p * radius, tint, uv);
                vertices.AddTriangle(0, i + 1, (i + 1) % RimSegments + 1);
            }
        }

        protected override void OnDestroy()
        {
            if (terrainMap != null) Destroy(terrainMap);
            base.OnDestroy();
        }
    }
}
