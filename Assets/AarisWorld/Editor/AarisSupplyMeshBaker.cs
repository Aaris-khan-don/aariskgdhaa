using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    // Bake the small supply meshes against their shared, padded 4x4 texture atlas.
    public static class AarisSupplyMeshBaker
    {
        private enum Tile
        {
            CaseMark, RedPolymer, Graphite, Gunmetal,
            RedRib, Rubber, OliveFabric, OliveShell,
            Hem, CrateMark, OliveSteel, Latch,
            AmberStencil
        }

        private sealed class Builder
        {
            private readonly List<Vector3> vertices = new List<Vector3>(2048);
            private readonly List<Vector2> uv = new List<Vector2>(2048);
            private readonly List<int> indices = new List<int>(3072);

            private void Vertex(Vector3 position, Tile tile, float u, float v)
            {
                const float padding = 8f / 128f;
                int cell = (int)tile;
                vertices.Add(position);
                uv.Add(new Vector2(
                    (cell % 4 + Mathf.Lerp(padding, 1f - padding, u)) * .25f,
                    (cell / 4 + Mathf.Lerp(padding, 1f - padding, v)) * .25f));
            }

            private void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Tile tile)
            {
                int start = vertices.Count;
                Vertex(a, tile, 0f, 0f);
                Vertex(b, tile, 0f, 1f);
                Vertex(c, tile, 1f, 1f);
                Vertex(d, tile, 1f, 0f);
                Triangle(start, start + 1, start + 2);
                Triangle(start, start + 2, start + 3);
            }

            private void Triangle(int a, int b, int c)
            {
                indices.Add(a);
                indices.Add(b);
                indices.Add(c);
            }

            internal void Box(Vector3 center, Vector3 size, float bevel, Tile sides,
                Tile? top = null)
            {
                Vector3 half = size * .5f;
                float cut = Mathf.Min(bevel, Mathf.Min(half.x, Mathf.Min(half.y, half.z)) * .8f);
                var rings = new Vector3[4][];
                for (int ring = 0; ring < rings.Length; ring++)
                {
                    float inset = ring == 0 || ring == 3 ? cut : 0f;
                    float x = half.x - inset;
                    float z = half.z - inset;
                    float y = ring < 2 ? -half.y + ring * cut : half.y - (3 - ring) * cut;
                    // Octagonal corner bevels keep the profiles readable from
                    // the normal shoulder camera while the atlas supplies grain.
                    float corner = Mathf.Min(cut, Mathf.Min(x, z) * .5f);
                    rings[ring] = new[]
                    {
                        center + new Vector3(-x + corner, y, -z),
                        center + new Vector3(x - corner, y, -z),
                        center + new Vector3(x, y, -z + corner),
                        center + new Vector3(x, y, z - corner),
                        center + new Vector3(x - corner, y, z),
                        center + new Vector3(-x + corner, y, z),
                        center + new Vector3(-x, y, z - corner),
                        center + new Vector3(-x, y, -z + corner)
                    };
                }
                for (int i = 0; i < 8; i++)
                {
                    int j = (i + 1) % 8;
                    for (int ring = 0; ring < 3; ring++)
                        Face(rings[ring][i], rings[ring + 1][i],
                            rings[ring + 1][j], rings[ring][j], sides);
                }
                Cover(rings[0], center, size, sides, false);
                Cover(rings[3], center, size, top ?? sides, true);
            }

            private void Cover(Vector3[] ring, Vector3 center, Vector3 size, Tile tile, bool upper)
            {
                int start = vertices.Count;
                foreach (Vector3 p in ring)
                    Vertex(p, tile, .5f + (p.x - center.x) / size.x,
                        .5f + (p.z - center.z) / size.z);
                for (int i = 1; i + 1 < ring.Length; i++)
                {
                    if (upper) Triangle(start, start + i + 1, start + i);
                    else Triangle(start, start + i, start + i + 1);
                }
            }

            internal void HelmetProfile(Vector3[] rings, Tile tile)
            {
                const int segments = 28;
                int start = vertices.Count;
                for (int r = 0; r < rings.Length; r++)
                {
                    Vector3 ring = rings[r];
                    for (int i = 0; i <= segments; i++)
                    {
                        float u = i / (float)segments;
                        float angle = u * Mathf.PI * 2f;
                        float x = Mathf.Cos(angle) * ring.x;
                        float z = Mathf.Sin(angle) * ring.z;
                        Vertex(new Vector3(x, ring.y, z), tile, u, r / (float)(rings.Length - 1));
                    }
                }
                for (int r = 0; r + 1 < rings.Length; r++)
                for (int i = 0; i < segments; i++)
                {
                    int a = start + r * (segments + 1) + i;
                    int b = a + segments + 1;
                    Triangle(a, b, b + 1);
                    Triangle(a, b + 1, a + 1);
                }
            }

            internal Mesh Finish(string name)
            {
                var mesh = new Mesh { name = name };
                mesh.SetVertices(vertices);
                mesh.SetUVs(0, uv);
                mesh.SetTriangles(indices, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                return mesh;
            }
        }

        private static Mesh Medical()
        {
            var b = new Builder();
            b.Box(new Vector3(0f, .059f, 0f), new Vector3(.46f, .112f, .316f), .022f, Tile.RedPolymer);
            b.Box(new Vector3(0f, .143f, 0f), new Vector3(.47f, .064f, .326f), .014f, Tile.RedPolymer, Tile.CaseMark);
            b.Box(new Vector3(0f, .114f, 0f), new Vector3(.465f, .014f, .319f), .004f, Tile.Rubber);

            for (int side = -1; side <= 1; side += 2)
            {
                b.Box(new Vector3(side * .180f, .012f, 0f), new Vector3(.051f, .024f, .308f), .007f, Tile.Rubber);
                b.Box(new Vector3(side * .149f, .107f, -.164f), new Vector3(.053f, .051f, .025f), .006f, Tile.Graphite);
                b.Box(new Vector3(side * .149f, .123f, -.179f), new Vector3(.039f, .024f, .011f), .004f, Tile.Latch);
                b.Box(new Vector3(side * .146f, .113f, .166f), new Vector3(.059f, .031f, .020f), .005f, Tile.Gunmetal);
                b.Box(new Vector3(side * .055f, .084f, -.177f), new Vector3(.025f, .026f, .051f), .005f, Tile.Graphite);
                b.Box(new Vector3(side * .194f, .176f, 0f), new Vector3(.018f, .012f, .213f), .004f, Tile.RedRib);
            }
            b.Box(new Vector3(0f, .084f, -.203f), new Vector3(.135f, .028f, .021f), .006f, Tile.Rubber);
            return b.Finish("Tactical medical hard case");
        }

        private static Mesh Helmet()
        {
            var b = new Builder();
            b.HelmetProfile(new[]
            {
                new Vector3(.148f, .025f, .133f), new Vector3(.153f, .058f, .136f),
                new Vector3(.142f, .102f, .131f), new Vector3(.113f, .150f, .106f),
                new Vector3(.062f, .177f, .062f), new Vector3(.001f, .188f, .001f)
            }, Tile.OliveFabric);
            b.HelmetProfile(new[]
            {
                new Vector3(.132f, 0f, .123f), new Vector3(.147f, .011f, .131f),
                new Vector3(.150f, .027f, .135f)
            }, Tile.Hem);
            b.Box(new Vector3(0f, .051f, -.132f), new Vector3(.162f, .024f, .055f), .009f, Tile.OliveShell);
            b.Box(new Vector3(0f, .093f, -.137f), new Vector3(.063f, .041f, .019f), .006f, Tile.Graphite);
            b.Box(new Vector3(0f, .096f, -.149f), new Vector3(.027f, .017f, .012f), .003f, Tile.Gunmetal);
            for (int side = -1; side <= 1; side += 2)
            {
                b.Box(new Vector3(side * .149f, .064f, .012f),
                    new Vector3(.023f, .034f, .152f), .008f, Tile.Graphite);
                b.Box(new Vector3(side * .161f, .067f, .012f),
                    new Vector3(.009f, .013f, .103f), .003f, Tile.Gunmetal);
                b.Box(new Vector3(side * .138f, .031f, .085f),
                    new Vector3(.020f, .022f, .028f), .004f, Tile.Hem);
            }
            return b.Finish("Tactical high-cut ballistic helmet");
        }

        private static Mesh Crate()
        {
            var b = new Builder();
            b.Box(new Vector3(0f, .154f, 0f), new Vector3(.642f, .308f, .415f), .020f, Tile.OliveSteel);
            b.Box(new Vector3(0f, .327f, 0f), new Vector3(.655f, .055f, .43f), .015f, Tile.OliveSteel, Tile.CrateMark);
            b.Box(new Vector3(0f, .299f, 0f), new Vector3(.639f, .013f, .415f), .003f, Tile.Graphite);
            for (int side = -1; side <= 1; side += 2)
            {
                float x = side * .216f;
                b.Box(new Vector3(x, .355f, 0f), new Vector3(.041f, .026f, .40f), .008f, Tile.OliveSteel);
                b.Box(new Vector3(x, .287f, -.214f), new Vector3(.045f, .079f, .019f), .005f, Tile.Gunmetal);
                b.Box(new Vector3(x, .266f, -.228f), new Vector3(.047f, .021f, .018f), .004f, Tile.Latch);
                b.Box(new Vector3(0f, .089f, side * .203f), new Vector3(.52f, .028f, .024f), .006f, Tile.OliveSteel);
                b.Box(new Vector3(side * .321f, .148f, 0f), new Vector3(.026f, .062f, .128f), .007f, Tile.Graphite);
            }
            b.Box(new Vector3(0f, .22f, -.207f), new Vector3(.14f, .020f, .006f), .002f, Tile.AmberStencil);
            return b.Finish("Stamped ammunition transport case");
        }

        [MenuItem("Aaris/Art/Bake shared ground supply meshes")]
        public static void Bake()
        {
            WriteMesh(Medical(), "AarisLootMedical");
            WriteMesh(Helmet(), "AarisLootHelmet");
            WriteMesh(Crate(), "AarisLootAmmoCrate");
            AssetDatabase.SaveAssets();
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        private static void WriteMesh(Mesh generated, string resourceName)
        {
            string path = "Assets/Resources/" + resourceName + ".asset";
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(generated, path);
            }
            else
            {
                EditorUtility.CopySerialized(generated, existing);
                EditorUtility.SetDirty(existing);
                Object.DestroyImmediate(generated);
            }
        }
    }
}
