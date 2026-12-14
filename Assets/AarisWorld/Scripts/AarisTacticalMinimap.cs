using System;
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
        private const int TextureSide = 384;
        private const int RimSegments = 64;
        private const double BuildSliceSeconds = .0009;
        private const float SeaLevel = -38.07552f;
        private static readonly Vector2[] Rim = CreateRim();
        private static readonly Color32 Water = new Color32(19, 34, 51, 255);
        private static Texture2D savedIslandRelief;
        private static Rect savedIslandBounds;
        private Texture2D terrainMap;
        private bool usesBakedRelief;
        private Vector2 origin, extent, viewCenter;
        private Vector2 viewRight = Vector2.right * ViewMetres;
        private Vector2 viewUp = Vector2.up * ViewMetres;
        private float heading;

        [Serializable] private sealed class Landmarks { public Road[] roads; public Vector2[] homes; }
        [Serializable] private sealed class Road { public float width; public Vector2[] points; }

        internal bool HasTerrain => terrainMap != null;
        internal Rect WorldBounds { get; private set; }
        internal Rect OverviewUv
        {
            get
            {
                Vector2 low = WorldUv(WorldBounds.min);
                Vector2 high = WorldUv(WorldBounds.max);
                return Rect.MinMaxRect(low.x, low.y, high.x, high.y);
            }
        }
        public override Texture mainTexture => terrainMap != null ? terrainMap : Texture2D.whiteTexture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSavedIslandRelief()
        {
            if (savedIslandRelief != null) Destroy(savedIslandRelief);
            savedIslandRelief = null;
            savedIslandBounds = default;
        }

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
            WorldBounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            // Keep a water border just outside the playable heightfields
            // when the 120m view clips the rectangular world edge.
            origin = min - Vector2.one * ViewMetres;
            extent = max - min + Vector2.one * (ViewMetres * 2f);
            bool useSavedIslandRelief = gameObject.scene.path == AarisMatchLoading.WorldScenePath;
            if (useSavedIslandRelief && WorldBounds == Rect.MinMaxRect(-1000f, -1000f, 1000f, 1000f))
            {
                var request = Resources.LoadAsync<Texture2D>("AarisIslandMinimap");
                yield return request;
                if (request.asset is Texture2D relief && relief.width == TextureSide && relief.height == TextureSide)
                {
                    usesBakedRelief = true;
                    UseTerrain(relief);
                    yield break;
                }
            }
            if (useSavedIslandRelief && savedIslandRelief != null && savedIslandBounds == WorldBounds)
            {
                UseTerrain(savedIslandRelief);
                yield break;
            }
            var colors = new Color32[TextureSide * TextureSide];
            float cellX = extent.x / TextureSide, cellZ = extent.y / TextureSide;
            double deadline = Time.realtimeSinceStartupAsDouble + BuildSliceSeconds;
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
                // Bound CPU time and rows. A low rendering frame rate alone
                // should not hold up the map when sampling still fits the slice.
                if (row % 12 == 11 || Time.realtimeSinceStartupAsDouble >= deadline)
                {
                    yield return null;
                    deadline = Time.realtimeSinceStartupAsDouble + BuildSliceSeconds;
                }
            }
            // The road centre lines and landmark locations come from the same
            // map layout that authored the world, in native X/Z metres.
            var source = Resources.Load<TextAsset>("AarisTacticalLandmarks");
            var landmarks = source != null ? JsonUtility.FromJson<Landmarks>(source.text) : null;
            if (landmarks?.roads != null)
                foreach (var road in landmarks.roads)
                {
                    for (int i = 1; i < road.points.Length; i++)
                    {
                        PaintRoad(colors, road.points[i - 1], road.points[i], road.width);
                        if (Time.realtimeSinceStartupAsDouble < deadline) continue;
                        yield return null;
                        deadline = Time.realtimeSinceStartupAsDouble + BuildSliceSeconds;
                    }
                }
            if (landmarks?.homes != null)
                foreach (Vector2 home in landmarks.homes)
                    PaintHome(colors, home, new Color32(169, 156, 123, 255));
            var world = FindFirstObjectByType<AarisWeaponLootWorld>();
            AarisCompoundLootPlan plan = world != null ? world.CompoundPlan : null;
            if (plan != null)
                for (int i = 0; i < plan.AuthoredHomeCount; i++)
                {
                    var home = plan.GetHome(i);
                    PaintHome(colors, Horizontal(home.Center), home.IsPremium
                        ? new Color32(191, 154, 103, 255) : new Color32(147, 145, 119, 255));
                }
            var finished = new Texture2D(TextureSide, TextureSide, TextureFormat.RGBA32, false)
            {
                name = "Aaris tactical terrain relief",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            finished.SetPixels32(colors);
            finished.Apply(false, true);
            if (useSavedIslandRelief && savedIslandRelief == null)
            {
                // Keep only the immutable 576 KiB texture across the launcher.
                // Target, marker and input state still belong to the new scene.
                finished.hideFlags = HideFlags.DontSave;
                savedIslandRelief = finished;
                savedIslandBounds = WorldBounds;
            }
            UseTerrain(finished);
        }

        private void UseTerrain(Texture2D texture)
        {
            terrainMap = texture;
            SetMaterialDirty();
            SetVerticesDirty();
        }

        private void PaintRoad(Color32[] pixels, Vector2 start, Vector2 end, float width)
        {
            float feather = Mathf.Max(extent.x, extent.y) / TextureSide;
            float reach = width * .5f + feather;
            Vector2 margin = Vector2.one * reach;
            Vector2 first = WorldUv(Vector2.Min(start, end) - margin) * TextureSide;
            Vector2 last = WorldUv(Vector2.Max(start, end) + margin) * TextureSide;
            Vector2 delta = end - start;
            float inverseLengthSquared = 1f / Mathf.Max(.001f, delta.sqrMagnitude);
            int lastX = Mathf.Min(TextureSide - 1, Mathf.FloorToInt(last.x));
            int lastY = Mathf.Min(TextureSide - 1, Mathf.FloorToInt(last.y));
            for (int y = Mathf.Max(0, Mathf.FloorToInt(first.y)); y <= lastY; y++)
                for (int x = Mathf.Max(0, Mathf.FloorToInt(first.x)); x <= lastX; x++)
                {
                    Vector2 world = origin + Vector2.Scale(extent,
                        new Vector2((x + .5f) / TextureSide, (y + .5f) / TextureSide));
                    float t = Mathf.Clamp01(Vector2.Dot(world - start, delta) * inverseLengthSquared);
                    float coverage = Mathf.Clamp01((reach - (world - (start + delta * t)).magnitude) / feather);
                    int target = y * TextureSide + x;
                    pixels[target] = Color32.Lerp(pixels[target], new Color32(153, 154, 148, 255), coverage * .87f);
                }
        }

        private void PaintHome(Color32[] pixels, Vector2 home, Color32 ink)
        {
            if (!WorldBounds.Contains(home)) return;
            Vector2 point = WorldUv(home) * TextureSide;
            pixels[(int)point.y * TextureSide + (int)point.x] = ink;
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

        internal static Vector2 Horizontal(Vector3 world) => new Vector2(world.x, world.z);

        internal Vector2 WorldToView(Vector3 world)
        {
            Vector2 offset = Horizontal(world) - viewCenter;
            const float inverseScale = 1f / (ViewMetres * ViewMetres);
            return new Vector2(Vector2.Dot(offset, viewRight), Vector2.Dot(offset, viewUp)) * inverseScale;
        }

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
            if (!usesBakedRelief && terrainMap != null && terrainMap != savedIslandRelief) Destroy(terrainMap);
            base.OnDestroy();
        }
    }
}
