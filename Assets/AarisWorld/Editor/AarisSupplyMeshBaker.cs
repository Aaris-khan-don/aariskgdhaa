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
            AmberStencil, TanCordura, Webbing, ColdResin
        }

        private sealed class Builder
        {
            private readonly List<Vector3> vertices = new List<Vector3>(2048);
            private readonly List<Vector2> uv = new List<Vector2>(2048);
            private readonly List<int> indices = new List<int>(3072);
            internal Vector3 Origin;

            private void Vertex(Vector3 position, Tile tile, float u, float v)
            {
                const float padding = 8f / 128f;
                int cell = (int)tile;
                vertices.Add(position + Origin);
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

            internal void Profile(Vector3[] rings, Tile tile, int segments = 28,
                bool horizontal = false, bool helmetCut = false)
            {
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
                        float height = ring.y;
                        if (helmetCut)
                        {
                            // Front and rear keep their rim contact. The shell
                            // and its rubber edging rise over the two ears.
                            float side = Mathf.InverseLerp(.58f, .98f, Mathf.Abs(Mathf.Cos(angle)));
                            height += Mathf.Max(0f, .085f - height) * .56f *
                                Mathf.SmoothStep(0f, 1f, side);
                        }
                        Vector3 position = horizontal ? new Vector3(x, -z, height) : new Vector3(x, height, z);
                        Vertex(position, tile, u, r / (float)(rings.Length - 1));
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

            internal void SoftShell(Vector3[] centers, Vector2[] radii, Tile tile)
            {
                const int segments = 16;
                int first = vertices.Count;
                for (int row = 0; row < centers.Length; row++)
                {
                    for (int i = 0; i <= segments; i++)
                    {
                        float u = i / (float)segments;
                        float angle = u * Mathf.PI * 2f;
                        float x = Mathf.Cos(angle), z = Mathf.Sin(angle);
                        x = Mathf.Sign(x) * Mathf.Pow(Mathf.Abs(x), .58f);
                        z = Mathf.Sign(z) * Mathf.Pow(Mathf.Abs(z), .58f);
                        // A shallow uneven fold around the filled bag catches
                        // the light without adding a second surface or mesh.
                        float fullness = Mathf.Sin(row * Mathf.PI / (centers.Length - 1));
                        float fold = 1f + .047f * fullness * Mathf.Cos(angle * 5f + row * .87f);
                        Vector3 offset = new Vector3(x * radii[row].x * fold, 0f,
                            z * radii[row].y * fold);
                        Vertex(centers[row] + offset, tile, u, row / (float)(centers.Length - 1));
                    }
                }
                for (int row = 0; row < centers.Length - 1; row++)
                for (int i = 0; i < segments; i++)
                {
                    int a = first + row * (segments + 1) + i;
                    int b = a + segments + 1;
                    Triangle(a, b, b + 1);
                    Triangle(a, b + 1, a + 1);
                }
                int lid = first + (centers.Length - 1) * (segments + 1);
                for (int i = 1; i < segments - 1; i++)
                {
                    Triangle(first, first + i, first + i + 1);
                    Triangle(lid, lid + i + 1, lid + i);
                }
            }

            internal void Strap(float x, Vector2[] path, float width, float depth, Tile tile)
            {
                var corners = new Vector3[path.Length, 4];
                for (int i = 0; i < path.Length; i++)
                {
                    Vector2 direction = (path[Mathf.Min(i + 1, path.Length - 1)] -
                        path[Mathf.Max(0, i - 1)]).normalized;
                    Vector2 side = new Vector2(-direction.y, direction.x) * (depth * .5f);
                    Vector2 a = path[i] + side, b = path[i] - side;
                    corners[i, 0] = new Vector3(x - width * .5f, a.x, a.y);
                    corners[i, 1] = new Vector3(x + width * .5f, a.x, a.y);
                    corners[i, 2] = new Vector3(x + width * .5f, b.x, b.y);
                    corners[i, 3] = new Vector3(x - width * .5f, b.x, b.y);
                }
                for (int i = 0; i < path.Length - 1; i++)
                for (int j = 0; j < 4; j++)
                {
                    int next = (j + 1) % 4;
                    Face(corners[i, j], corners[i, next], corners[i + 1, next], corners[i + 1, j], tile);
                }
                int end = path.Length - 1;
                Face(corners[0, 3], corners[0, 2], corners[0, 1], corners[0, 0], tile);
                Face(corners[end, 0], corners[end, 1], corners[end, 2], corners[end, 3], tile);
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
            AppendHelmet(b);
            return b.Finish("Tactical high-cut ballistic helmet");
        }

        private static void AppendHelmet(Builder b)
        {
            b.Profile(new[]
            {
                new Vector3(.148f, .025f, .133f), new Vector3(.153f, .058f, .136f),
                new Vector3(.142f, .102f, .131f), new Vector3(.113f, .150f, .106f),
                new Vector3(.062f, .177f, .062f), new Vector3(.001f, .188f, .001f)
            }, Tile.OliveFabric, helmetCut: true);
            b.Profile(new[]
            {
                new Vector3(.132f, 0f, .123f), new Vector3(.147f, .011f, .131f),
                new Vector3(.150f, .027f, .135f)
            }, Tile.Hem, helmetCut: true);
            b.Box(new Vector3(0f, .061f, -.126f), new Vector3(.116f, .020f, .041f), .007f, Tile.OliveShell);
            b.Box(new Vector3(0f, .093f, -.137f), new Vector3(.063f, .041f, .019f), .006f, Tile.Graphite);
            b.Box(new Vector3(0f, .096f, -.149f), new Vector3(.027f, .017f, .012f), .003f, Tile.Gunmetal);
            for (int side = -1; side <= 1; side += 2)
            {
                b.Box(new Vector3(side * .147f, .083f, .012f),
                    new Vector3(.020f, .029f, .132f), .008f, Tile.Graphite);
                b.Box(new Vector3(side * .156f, .086f, .012f),
                    new Vector3(.008f, .010f, .094f), .003f, Tile.Gunmetal);
                b.Box(new Vector3(side * .133f, .051f, .086f),
                    new Vector3(.020f, .022f, .028f), .004f, Tile.Hem);
            }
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

        private static Mesh Backpack()
        {
            var b = new Builder();
            // The bag rests on its padded back. Filled fabric bulges
            // between its side zipper, expansion straps, and front pocket.
            b.SoftShell(new[]
            {
                new Vector3(.008f, .001f, .009f), new Vector3(0f, .042f, .006f),
                new Vector3(-.007f, .103f, .007f), new Vector3(-.014f, .155f, .018f),
                new Vector3(-.021f, .183f, .033f), new Vector3(-.030f, .198f, .055f)
            }, new[]
            {
                new Vector2(.145f, .193f), new Vector2(.192f, .248f),
                new Vector2(.203f, .267f), new Vector2(.180f, .245f),
                new Vector2(.147f, .201f), new Vector2(.096f, .139f)
            }, Tile.TanCordura);
            // The two pockets form separate padded panels across the gusset.
            // Their raised seam and zipper use the same atlas as the bag.
            b.Box(new Vector3(-.016f, .173f, .065f), new Vector3(.296f, .112f, .242f), .035f, Tile.OliveFabric);
            b.Box(new Vector3(.004f, .170f, -.131f), new Vector3(.252f, .104f, .168f), .025f, Tile.OliveFabric);
            b.Box(new Vector3(-.004f, .216f, -.193f), new Vector3(.217f, .012f, .017f), .004f, Tile.Hem);
            b.Box(new Vector3(.081f, .222f, -.196f), new Vector3(.024f, .010f, .022f), .004f, Tile.Latch);
            b.Box(new Vector3(.023f, .235f, .063f), new Vector3(.083f, .014f, .075f), .005f, Tile.Hem, Tile.CaseMark);

            for (int side = -1; side <= 1; side += 2)
            {
                float x = side * .084f;
                b.Strap(x, new[]
                {
                    new Vector2(.087f, -.161f), new Vector2(.113f, -.233f),
                    new Vector2(.103f, -.287f), new Vector2(.067f, -.322f),
                    new Vector2(.028f, -.285f), new Vector2(.018f, -.181f)
                }, .037f, .009f, Tile.Webbing);
                b.Box(new Vector3(x, .110f, -.261f), new Vector3(.047f, .020f, .040f), .006f, Tile.Graphite);
                b.Box(new Vector3(side * .173f, .128f, .041f), new Vector3(.022f, .024f, .257f), .008f, Tile.Webbing);
            }
            b.Box(new Vector3(0f, .056f, -.319f), new Vector3(.106f, .026f, .023f), .009f, Tile.Webbing);
            b.Box(new Vector3(.179f, .132f, -.006f), new Vector3(.027f, .015f, .040f), .004f, Tile.Gunmetal);
            return b.Finish("Cordura medical backpack");
        }

        private static Mesh VestKit()
        {
            var b = new Builder();
            // The chest plate ends below two separate padded shoulders,
            // leaving an open neck and readable arm cutouts on the floor.
            b.Box(new Vector3(-.205f, .031f, -.030f), new Vector3(.368f, .060f, .310f), .026f, Tile.Webbing);
            b.SoftShell(new[]
            {
                new Vector3(-.208f, .041f, -.041f), new Vector3(-.208f, .072f, -.047f),
                new Vector3(-.208f, .104f, -.052f), new Vector3(-.209f, .121f, -.052f)
            }, new[]
            {
                new Vector2(.160f, .145f), new Vector2(.166f, .147f),
                new Vector2(.143f, .133f), new Vector2(.126f, .112f)
            }, Tile.OliveFabric);
            b.Box(new Vector3(-.209f, .124f, .020f), new Vector3(.243f, .025f, .081f), .011f, Tile.TanCordura);
            for (int i = 0; i < 3; i++)
            {
                float x = -.310f + i * .101f;
                float height = i == 1 ? .135f : .125f;
                b.Box(new Vector3(x, height, -.104f), new Vector3(.082f, .071f, .139f), .022f, Tile.TanCordura);
                b.Box(new Vector3(x, height + .036f, -.065f), new Vector3(.080f, .016f, .048f), .006f, Tile.Webbing);
                b.Box(new Vector3(x, height + .038f, -.092f), new Vector3(.031f, .019f, .028f), .006f, Tile.Graphite);
            }
            for (int side = -1; side <= 1; side += 2)
            {
                float x = -.208f + side * .132f;
                b.Strap(x, new[]
                {
                    new Vector2(.053f, .060f), new Vector2(.103f, .133f),
                    new Vector2(.101f, .222f), new Vector2(.049f, .251f),
                    new Vector2(.018f, .169f), new Vector2(.020f, .103f)
                }, .064f, .018f, Tile.Webbing);
                b.Box(new Vector3(x, .105f, .174f), new Vector3(.065f, .031f, .048f), .009f, Tile.Graphite);
                b.Box(new Vector3(-.208f + side * .171f, .033f, -.075f), new Vector3(.090f, .052f, .120f), .017f, Tile.Webbing);
            }
            b.Box(new Vector3(-.205f, .139f, .035f), new Vector3(.090f, .012f, .040f), .003f, Tile.Graphite, Tile.AmberStencil);
            // This protection pickup includes the helmet it awards.
            b.Origin = new Vector3(.211f, .002f, .010f);
            AppendHelmet(b);
            return b.Finish("Plate carrier and helmet kit");
        }

        private static Mesh GlooCanister()
        {
            var b = new Builder { Origin = new Vector3(0f, .070f, 0f) };
            b.Profile(new[]
            {
                new Vector3(.046f, -.140f, .046f), new Vector3(.063f, -.116f, .063f),
                new Vector3(.063f, .112f, .063f), new Vector3(.050f, .133f, .050f)
            }, Tile.ColdResin, 18, true);
            for (int side = -1; side <= 1; side += 2)
            {
                float z = side < 0 ? -.123f : .122f;
                b.Profile(new[]
                {
                    new Vector3(.0002f, z - .027f, .0002f), new Vector3(.065f, z - .022f, .065f),
                    new Vector3(.070f, z - .014f, .070f), new Vector3(.070f, z + .013f, .070f),
                    new Vector3(.066f, z + .020f, .066f), new Vector3(.0002f, z + .023f, .0002f)
                }, Tile.Graphite, 18, true);
                b.Box(new Vector3(side * .040f, .045f, .002f), new Vector3(.028f, .018f, .183f), .005f, Tile.Gunmetal);
            }
            b.Box(new Vector3(0f, .063f, .001f), new Vector3(.065f, .010f, .099f), .004f, Tile.ColdResin, Tile.AmberStencil);
            b.Box(new Vector3(0f, .036f, .157f), new Vector3(.059f, .029f, .043f), .008f, Tile.Latch);
            return b.Finish("Frosted Gloo charge canister");
        }

        private static Mesh FragPickup()
        {
            var b = new Builder { Origin = new Vector3(0f, .063f, 0f) };
            b.Profile(new[]
            {
                new Vector3(.001f, -.091f, .001f), new Vector3(.033f, -.088f, .033f),
                new Vector3(.052f, -.069f, .052f), new Vector3(.061f, -.042f, .061f),
                new Vector3(.062f, -.017f, .062f), new Vector3(.058f, .010f, .058f),
                new Vector3(.046f, .032f, .046f), new Vector3(.027f, .045f, .027f)
            }, Tile.OliveSteel, 20, true);
            b.Box(new Vector3(0f, .005f, .055f), new Vector3(.063f, .054f, .047f), .012f, Tile.Gunmetal);
            b.Box(new Vector3(.039f, .050f, -.019f), new Vector3(.026f, .013f, .143f), .005f, Tile.Latch);
            b.Box(new Vector3(0f, .053f, .074f), new Vector3(.070f, .016f, .022f), .005f, Tile.Gunmetal);
            b.Box(new Vector3(-.018f, .052f, -.036f), new Vector3(.026f, .009f, .062f), .003f, Tile.OliveSteel, Tile.AmberStencil);
            return b.Finish("Ground fragmentation grenade");
        }

        [MenuItem("Aaris/Art/Bake shared ground supply meshes")]
        public static void Bake()
        {
            BakeAssets();
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        internal static void BakeAssets()
        {
            WriteMesh(Medical(), "AarisLootMedical");
            WriteMesh(Helmet(), "AarisLootHelmet");
            WriteMesh(Crate(), "AarisLootAmmoCrate");
            WriteMesh(Backpack(), "AarisLootBackpack");
            WriteMesh(VestKit(), "AarisLootVestKit");
            WriteMesh(GlooCanister(), "AarisLootGlooCanister");
            WriteMesh(FragPickup(), "AarisLootFragPickup");
        }

        private static void WriteMesh(Mesh generated, string resourceName)
        {
            string path = "Assets/Resources/" + resourceName + ".asset";
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(generated, path);
                AssetDatabase.SaveAssetIfDirty(generated);
            }
            else
            {
                EditorUtility.CopySerialized(generated, existing);
                EditorUtility.SetDirty(existing);
                Object.DestroyImmediate(generated);
                AssetDatabase.SaveAssetIfDirty(existing);
            }
        }
    }
}
