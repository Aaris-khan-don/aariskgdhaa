#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Original game artwork, baked once into the existing persistent assets.
    // +Z is forward. Two shared finishes serve every part; no runtime mesh work.
    public static class AarisCompactPistolBake
    {
        private const string Folder = "Assets/Resources/AarisWeapons/Authored/Pistol";
        private const int Steel = 0;
        private const int Polymer = 1;

        private static Vector3 UnitDirection(Vector3 value)
        {
            float squared = value.sqrMagnitude;
            // Cross products encode face area, so valid millimetre bevels
            // can be below Vector3.normalized's world-vector cutoff. Keep
            // the existing triangle degeneracy threshold and divide directly.
            if (float.IsNaN(squared) || float.IsInfinity(squared) || squared < 1e-16f)
                throw new InvalidOperationException("PISTOL_GEOMETRY_DIRECTION_INVALID squared=" + squared);
            return value / Mathf.Sqrt(squared);
        }

        private static void VerifyUnitNormals(Mesh mesh)
        {
            Vector3[] values = mesh.normals;
            if (mesh.vertexCount == 0 || values.Length != mesh.vertexCount)
                throw new InvalidOperationException("PISTOL_GEOMETRY_NORMAL_COUNT_INVALID");
            for (int i = 0; i < values.Length; i++)
            {
                float squared = values[i].sqrMagnitude;
                if (float.IsNaN(squared) || float.IsInfinity(squared) || Mathf.Abs(squared - 1f) > .0001f)
                    throw new InvalidOperationException("PISTOL_GEOMETRY_NORMAL_INVALID vertex=" + i);
            }
            Debug.Log("AARIS_PISTOL_NORMALS_PASS vertices=" + values.Length);
        }

        private static void VerifyTangentsAndTriangles(Mesh mesh)
        {
            Vector3[] points = mesh.vertices;
            Vector4[] tangents = mesh.tangents;
            if (points.Length != mesh.vertexCount || tangents.Length != points.Length)
                throw new InvalidOperationException("PISTOL_GEOMETRY_TANGENT_COUNT_INVALID");
            for (int i = 0; i < tangents.Length; i++)
            {
                Vector4 tangent = tangents[i];
                float squared = tangent.x * tangent.x + tangent.y * tangent.y + tangent.z * tangent.z;
                if (float.IsNaN(squared) || float.IsInfinity(squared) ||
                    Mathf.Abs(squared - 1f) > .0001f ||
                    float.IsNaN(tangent.w) || float.IsInfinity(tangent.w) ||
                    Mathf.Abs(Mathf.Abs(tangent.w) - 1f) > .0001f)
                    throw new InvalidOperationException("PISTOL_GEOMETRY_TANGENT_INVALID vertex=" + i);
            }
            int[] triangles = mesh.triangles;
            if (triangles.Length == 0 || triangles.Length % 3 != 0)
                throw new InvalidOperationException("PISTOL_GEOMETRY_TRIANGLE_COUNT_INVALID");
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                if (a < 0 || b < 0 || c < 0 || a >= points.Length || b >= points.Length || c >= points.Length)
                    throw new InvalidOperationException("PISTOL_GEOMETRY_TRIANGLE_INDEX_INVALID triangle=" + i / 3);
                float squared = Vector3.Cross(points[b] - points[a], points[c] - points[a]).sqrMagnitude;
                // The same area threshold used by Geometry.Triangle must also
                // hold for the second triangle emitted by every quad.
                if (float.IsNaN(squared) || float.IsInfinity(squared) || squared < 1e-16f)
                    throw new InvalidOperationException("PISTOL_GEOMETRY_TRIANGLE_INVALID triangle=" + i / 3);
            }
            Debug.Log("AARIS_PISTOL_TANGENTS_AND_TRIANGLES_PASS tangents=" + tangents.Length +
                " triangles=" + triangles.Length / 3);
        }

        private sealed class Geometry
        {
            private readonly List<Vector3> vertices = new List<Vector3>(4096);
            private readonly List<Vector3> normals = new List<Vector3>(4096);
            private readonly List<Vector2> uv = new List<Vector2>(4096);
            private readonly List<int>[] indices = { new List<int>(4096), new List<int>(4096) };

            public void Quad(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                Vector3 outward)
            {
                Vector3 normal = UnitDirection(Vector3.Cross(b - a, c - a));
                if (Vector3.Dot(normal, outward) < 0f)
                {
                    Vector3 swap = b; b = d; d = swap;
                    normal = -normal;
                }
                QuadVertices(material, a, b, c, d, normal, normal, normal, normal);
            }

            public void SmoothQuad(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd)
            {
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), na + nb + nc + nd) < 0f)
                {
                    Vector3 swap = b; b = d; d = swap;
                    swap = nb; nb = nd; nd = swap;
                }
                QuadVertices(material, a, b, c, d, na, nb, nc, nd);
            }

            private void QuadVertices(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd)
            {
                Vector3 faceNormal = UnitDirection(Vector3.Cross(b - a, c - a));
                int start = vertices.Count;
                Vertex(a, na, faceNormal, material);
                Vertex(b, nb, faceNormal, material);
                Vertex(c, nc, faceNormal, material);
                Vertex(d, nd, faceNormal, material);
                indices[material].Add(start); indices[material].Add(start + 1); indices[material].Add(start + 2);
                indices[material].Add(start); indices[material].Add(start + 2); indices[material].Add(start + 3);
            }

            public void Triangle(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
            {
                Vector3 cross = Vector3.Cross(b - a, c - a);
                if (cross.sqrMagnitude < 1e-16f) return;
                if (Vector3.Dot(cross, outward) < 0f)
                {
                    Vector3 swap = b; b = c; c = swap;
                    cross = -cross;
                }
                Vector3 normal = UnitDirection(cross);
                int start = vertices.Count;
                Vertex(a, normal, normal, material);
                Vertex(b, normal, normal, material);
                Vertex(c, normal, normal, material);
                indices[material].Add(start); indices[material].Add(start + 1); indices[material].Add(start + 2);
            }

            private void Vertex(Vector3 position, Vector3 normal, Vector3 faceNormal, int material)
            {
                vertices.Add(position);
                normals.Add(UnitDirection(normal));
                // Side faces share a continuous projection through the slide
                // and grip. Horizontal and end faces use their own plane.
                float x = Mathf.Abs(faceNormal.x), y = Mathf.Abs(faceNormal.y), z = Mathf.Abs(faceNormal.z);
                float width = position.x / .046f + .5f;
                float length = (position.z + .112f) / .235f;
                float height = (position.y + .123f) / .167f;
                float u = z > x && z > y ? width : length;
                float v = y > x && y >= z ? width : height;
                uv.Add(new Vector2((material + .07f + .86f * u) * .5f, .07f + .86f * v));
            }

            public void Cap(int material, Vector3[] ring, Vector3 outward)
            {
                for (int i = 1; i < ring.Length - 1; i++)
                    Triangle(material, ring[0], ring[i], ring[i + 1], outward);
            }

            public Mesh Build()
            {
                int triangles = (indices[0].Count + indices[1].Count) / 3;
                if (triangles > 2200 || indices[0].Count == 0 || indices[1].Count == 0)
                    throw new InvalidOperationException("PISTOL_GEOMETRY_BUDGET_INVALID triangles=" + triangles);
                var mesh = new Mesh { name = "CompactPistolMesh" };
                mesh.SetVertices(vertices);
                mesh.SetNormals(normals);
                mesh.SetUVs(0, uv);
                mesh.subMeshCount = 2;
                mesh.SetTriangles(indices[Steel], Steel);
                mesh.SetTriangles(indices[Polymer], Polymer);
                mesh.RecalculateBounds();
                mesh.RecalculateTangents();
                return mesh;
            }
        }

        private static Material Finish(string name, float metal, float smoothness)
        {
            string path = Folder + "/" + name + ".mat";
            var result = AssetDatabase.LoadAssetAtPath<Material>(path);
            var shader = Shader.Find("Aaris/Mobile Subject Lit");
            var finish = AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "/PistolFinish.png");
            if (shader == null || finish == null) throw new InvalidOperationException("PISTOL_FINISH_ASSET_MISSING");
            if (result == null)
            {
                result = new Material(shader);
                AssetDatabase.CreateAsset(result, path);
            }
            result.shader = shader;
            result.name = name;
            result.SetTexture("_BaseMap", finish);
            result.SetColor("_BaseColor", Color.white);
            result.SetFloat("_Metallic", metal);
            result.SetFloat("_Smoothness", smoothness);
            result.EnableKeyword("_AARIS_WEAPON_FINISH");
            result.enableInstancing = true;
            EditorUtility.SetDirty(result);
            return result;
        }

        // Counterclockwise XY section as seen from +Z. Individual chamfer faces
        // retain their own normals, so a small bevel supplies a real catchlight.
        private static Vector3[] Section(float z, float halfWidth, float bottom, float top,
            float bottomBevel, float topBevel)
        {
            return new[] {
                new Vector3(-halfWidth + bottomBevel, bottom, z),
                new Vector3(halfWidth - bottomBevel, bottom, z),
                new Vector3(halfWidth, bottom + bottomBevel, z),
                new Vector3(halfWidth, top - topBevel, z),
                new Vector3(halfWidth - topBevel, top, z),
                new Vector3(-halfWidth + topBevel, top, z),
                new Vector3(-halfWidth, top - topBevel, z),
                new Vector3(-halfWidth, bottom + bottomBevel, z)
            };
        }

        private static void Loft(Geometry geometry, int material, Vector3[][] rings)
        {
            for (int r = 0; r < rings.Length - 1; r++)
                for (int i = 0; i < rings[r].Length; i++)
                    LoftFace(geometry, material, rings[r], rings[r + 1], i);
            geometry.Cap(material, rings[0], Vector3.back);
            geometry.Cap(material, rings[rings.Length - 1], Vector3.forward);
        }

        private static void LoftFace(Geometry geometry, int material, Vector3[] back, Vector3[] front, int i)
        {
            int next = (i + 1) % back.Length;
            Vector3 centre = Vector3.zero;
            for (int k = 0; k < back.Length; k++) centre += back[k] + front[k];
            centre /= back.Length * 2f;
            Vector3 outward = (back[i] + back[next] + front[i] + front[next]) * .25f - centre;
            outward.z = 0f;
            geometry.Quad(material, back[i], front[i], front[next], back[next], outward);
        }

        private static void Slide(Geometry geometry)
        {
            var rings = new[] {
                Section(-.112f, .0146f, .0014f, .0298f, .0020f, .0040f),
                Section(-.107f, .0160f, .0000f, .0315f, .0030f, .0050f),
                Section(-.045f, .0160f, .0000f, .0315f, .0030f, .0050f),
                Section(-.008f, .0160f, .0000f, .0315f, .0030f, .0050f),
                Section(.025f, .0160f, .0000f, .0315f, .0030f, .0050f),
                Section(.085f, .0160f, .0000f, .0315f, .0030f, .0050f),
                Section(.109f, .0145f, .0014f, .0296f, .0025f, .0045f),
                Section(.115f, .0134f, .0027f, .0278f, .0022f, .0040f)
            };
            for (int r = 0; r < rings.Length - 1; r++)
                for (int i = 0; i < rings[r].Length; i++)
                {
                    // Actual inset in the visible side face, not a floating dark decal.
                    if (r == 3 && i == 2) Port(geometry);
                    else LoftFace(geometry, Steel, rings[r], rings[r + 1], i);
                }
            geometry.Cap(Steel, rings[0], Vector3.back);
            geometry.Cap(Steel, rings[rings.Length - 1], Vector3.forward);

            // Rear slide serrations are bounded, shallow visual cues in the
            // existing two-submesh mesh, without tiny child GameObjects.
            for (int side = -1; side <= 1; side += 2)
                for (int i = 0; i < 6; i++)
                {
                    float z = -.096f + i * .0053f;
                    float x = side * .01612f;
                    Vector3 normal = new Vector3(side, 0f, 0f);
                    geometry.Quad(Polymer, new Vector3(x, .005f, z), new Vector3(x, .005f, z + .0012f),
                        new Vector3(x, .024f, z + .0032f), new Vector3(x, .024f, z + .0020f), normal);
                }
        }

        private static void Port(Geometry geometry)
        {
            const float x = .016f, insetX = .0145f;
            const float rear = -.008f, front = .025f, low = .003f, high = .0265f;
            const float openingRear = -.0055f, openingFront = .0225f, openingLow = .0130f, openingHigh = .0240f;
            SideQuad(geometry, Steel, x, rear, front, low, openingLow);
            SideQuad(geometry, Steel, x, rear, front, openingHigh, high);
            SideQuad(geometry, Steel, x, rear, openingRear, openingLow, openingHigh);
            SideQuad(geometry, Steel, x, openingFront, front, openingLow, openingHigh);
            Vector3[] outer = {
                new Vector3(x, openingLow, openingRear), new Vector3(x, openingLow, openingFront),
                new Vector3(x, openingHigh, openingFront), new Vector3(x, openingHigh, openingRear)
            };
            Vector3[] inner = {
                new Vector3(insetX, openingLow + .001f, openingRear + .001f),
                new Vector3(insetX, openingLow + .001f, openingFront - .001f),
                new Vector3(insetX, openingHigh - .001f, openingFront - .001f),
                new Vector3(insetX, openingHigh - .001f, openingRear + .001f)
            };
            for (int i = 0; i < 4; i++)
            {
                int next = (i + 1) % 4;
                geometry.Quad(Steel, outer[i], outer[next], inner[next], inner[i], Vector3.right);
            }
            geometry.Quad(Polymer, inner[0], inner[1], inner[2], inner[3], Vector3.right);
        }

        private static void SideQuad(Geometry geometry, int material, float x,
            float rear, float front, float low, float high)
        {
            geometry.Quad(material, new Vector3(x, low, rear), new Vector3(x, low, front),
                new Vector3(x, high, front), new Vector3(x, high, rear), Vector3.right);
        }

        private static void Frame(Geometry geometry)
        {
            Loft(geometry, Polymer, new[] {
                Section(-.109f, .0145f, -.0160f, -.0008f, .0025f, .0015f),
                Section(-.102f, .0170f, -.0200f, -.0008f, .0030f, .0015f),
                Section(-.033f, .0170f, -.0200f, -.0008f, .0030f, .0015f),
                Section(.033f, .0160f, -.0180f, -.0008f, .0030f, .0015f),
                Section(.084f, .0142f, -.0135f, -.0008f, .0025f, .0015f),
                Section(.096f, .0127f, -.0110f, -.0012f, .0020f, .0015f)
            });
            // Low-profile controls stay within the original grip-width envelope.
            SmallPrism(geometry, Steel, new Vector3(-.0171f, -.010f, -.045f), new Vector3(.0017f, .0055f, .013f), .00035f);
            SmallPrism(geometry, Steel, new Vector3(-.0158f, -.028f, -.046f), new Vector3(.0017f, .0060f, .006f), .00035f);
        }

        // Twenty vertices: rounded front/back straps joined by quiet side planes.
        // The ring normals follow the real taper and rake instead of smoothing
        // the entire gun, which would erase the slide's hard material edges.
        private static Vector3[] GripRing(float y, float z, float halfWidth, float halfDepth, float radius,
            out Vector3[] radialNormals)
        {
            const int cornerSteps = 5;
            var points = new Vector3[cornerSteps * 4];
            radialNormals = new Vector3[points.Length];
            for (int corner = 0; corner < 4; corner++)
            {
                float cx = (corner == 0 || corner == 3 ? 1f : -1f) * (halfWidth - radius);
                float cz = (corner < 2 ? 1f : -1f) * (halfDepth - radius);
                for (int step = 0; step < cornerSteps; step++)
                {
                    float angle = (corner * 90f + step * 90f / (cornerSteps - 1)) * Mathf.Deg2Rad;
                    float nx = Mathf.Cos(angle), nz = Mathf.Sin(angle);
                    int index = corner * cornerSteps + step;
                    points[index] = new Vector3(cx + nx * radius, y, z + cz + nz * radius);
                    radialNormals[index] = new Vector3(nx, 0f, nz);
                }
            }
            return points;
        }

        private static void RoundedGripLoft(Geometry geometry, int material, float[,] settings)
        {
            int count = settings.GetLength(0);
            var rings = new Vector3[count][];
            var radial = new Vector3[count][];
            var normals = new Vector3[count][];
            for (int r = 0; r < count; r++)
                rings[r] = GripRing(settings[r, 0], settings[r, 1], settings[r, 2], settings[r, 3], settings[r, 4], out radial[r]);
            for (int r = 0; r < count; r++)
            {
                normals[r] = new Vector3[rings[r].Length];
                for (int i = 0; i < rings[r].Length; i++)
                {
                    Vector3 along = rings[Mathf.Max(0, r - 1)][i] - rings[Mathf.Min(count - 1, r + 1)][i];
                    Vector3 around = new Vector3(-radial[r][i].z, 0f, radial[r][i].x);
                    Vector3 normal = UnitDirection(Vector3.Cross(along, around));
                    if (Vector3.Dot(normal, radial[r][i]) < 0f) normal = -normal;
                    normals[r][i] = normal;
                }
            }
            for (int r = 0; r < count - 1; r++)
                for (int i = 0; i < rings[r].Length; i++)
                {
                    int next = (i + 1) % rings[r].Length;
                    geometry.SmoothQuad(material, rings[r][i], rings[r + 1][i], rings[r + 1][next], rings[r][next],
                        normals[r][i], normals[r + 1][i], normals[r + 1][next], normals[r][next]);
                }
            geometry.Cap(material, rings[0], Vector3.up);
            geometry.Cap(material, rings[count - 1], Vector3.down);
        }

        private static void Grip(Geometry geometry)
        {
            RoundedGripLoft(geometry, Polymer, new float[,] {
                { -.016f, -.066f, .0145f, .0260f, .0050f },
                { -.028f, -.067f, .0152f, .0255f, .0050f },
                { -.049f, -.073f, .0161f, .0245f, .0055f },
                { -.075f, -.077f, .0163f, .0243f, .0060f },
                { -.102f, -.081f, .0152f, .0233f, .0060f },
                { -.113f, -.083f, .0144f, .0225f, .0055f },
                { -.117f, -.083f, .0134f, .0210f, .0050f }
            });
            RoundedGripLoft(geometry, Polymer, new float[,] {
                { -.1145f, -.083f, .0152f, .0230f, .0050f },
                { -.1195f, -.083f, .0158f, .0235f, .0055f },
                { -.1220f, -.083f, .0146f, .0225f, .0050f }
            });
        }

        // Sweep a bevelled strip through a Y/Z curve. Its open centre contains
        // no faces: the frame and this U shape form a real trigger-guard opening.
        private static void CurvedStrip(Geometry geometry, int material, Vector2[] path, float halfWidth,
            float halfThickness, float bevel)
        {
            var rings = new Vector3[path.Length][];
            for (int p = 0; p < path.Length; p++)
            {
                Vector2 tangent = (path[Mathf.Min(path.Length - 1, p + 1)] - path[Mathf.Max(0, p - 1)]).normalized;
                Vector2 outward = new Vector2(-tangent.y, tangent.x);
                Vector2[] section = {
                    new Vector2(-halfWidth + bevel, -halfThickness), new Vector2(halfWidth - bevel, -halfThickness),
                    new Vector2(halfWidth, -halfThickness + bevel), new Vector2(halfWidth, halfThickness - bevel),
                    new Vector2(halfWidth - bevel, halfThickness), new Vector2(-halfWidth + bevel, halfThickness),
                    new Vector2(-halfWidth, halfThickness - bevel), new Vector2(-halfWidth, -halfThickness + bevel)
                };
                rings[p] = new Vector3[section.Length];
                for (int i = 0; i < section.Length; i++)
                    rings[p][i] = new Vector3(section[i].x, path[p].x + outward.x * section[i].y,
                        path[p].y + outward.y * section[i].y);
            }
            for (int p = 0; p < path.Length - 1; p++)
                for (int i = 0; i < rings[p].Length; i++)
                {
                    int next = (i + 1) % rings[p].Length;
                    Vector3 centre = new Vector3(0f, (path[p].x + path[p + 1].x) * .5f, (path[p].y + path[p + 1].y) * .5f);
                    Vector3 outward = (rings[p][i] + rings[p][next] + rings[p + 1][i] + rings[p + 1][next]) * .25f - centre;
                    geometry.Quad(material, rings[p][i], rings[p + 1][i], rings[p + 1][next], rings[p][next], outward);
                }
            Vector2 start = path[0] - path[1], end = path[path.Length - 1] - path[path.Length - 2];
            geometry.Cap(material, rings[0], new Vector3(0f, start.x, start.y));
            geometry.Cap(material, rings[path.Length - 1], new Vector3(0f, end.x, end.y));
        }

        private static void GuardAndTrigger(Geometry geometry)
        {
            CurvedStrip(geometry, Polymer, new[] {
                new Vector2(-.020f, -.039f), new Vector2(-.031f, -.037f),
                new Vector2(-.040f, -.034f), new Vector2(-.046f, -.028f),
                new Vector2(-.049f, -.020f), new Vector2(-.0495f, -.006f),
                new Vector2(-.0490f, .009f), new Vector2(-.046f, .021f),
                new Vector2(-.041f, .028f), new Vector2(-.033f, .031f),
                new Vector2(-.022f, .031f), new Vector2(-.017f, .029f)
            }, .0068f, .0027f, .0009f);
            CurvedStrip(geometry, Steel, new[] {
                new Vector2(-.018f, -.009f), new Vector2(-.024f, -.012f),
                new Vector2(-.030f, -.013f), new Vector2(-.035f, -.0115f),
                new Vector2(-.039f, -.008f)
            }, .0028f, .0013f, .0004f);
        }

        private static void Muzzle(Geometry geometry)
        {
            const int segments = 20;
            const float y = .0126f, back = .1152f, face = .123f;
            const float outerRadius = .0084f, lipRadius = .0077f, boreRadius = .0051f;
            for (int i = 0; i < segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments, b = (i + 1) * Mathf.PI * 2f / segments;
                Vector3 na = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                Vector3 nb = new Vector3(Mathf.Cos(b), Mathf.Sin(b), 0f);
                Vector3 centreBack = new Vector3(0f, y, back), centreLip = new Vector3(0f, y, face - .0008f);
                Vector3 centreFace = new Vector3(0f, y, face);
                geometry.SmoothQuad(Steel, centreBack + na * outerRadius, centreBack + nb * outerRadius,
                    centreLip + nb * outerRadius, centreLip + na * outerRadius, na, nb, nb, na);
                geometry.Quad(Steel, centreLip + na * outerRadius, centreLip + nb * outerRadius,
                    centreFace + nb * lipRadius, centreFace + na * lipRadius, (na + nb).normalized + Vector3.forward);
                geometry.Quad(Steel, centreFace + na * lipRadius, centreFace + nb * lipRadius,
                    centreFace + nb * boreRadius, centreFace + na * boreRadius, Vector3.forward);
                // The inner wall and its distant dark end sit behind the lip;
                // there is deliberately no opaque disk across the muzzle face.
                geometry.SmoothQuad(Polymer, centreFace + na * boreRadius, centreFace + nb * boreRadius,
                    centreBack + nb * boreRadius, centreBack + na * boreRadius, -na, -nb, -nb, -na);
                geometry.Triangle(Polymer, centreBack, centreBack + na * boreRadius, centreBack + nb * boreRadius, Vector3.forward);
            }
        }

        private static void SmallPrism(Geometry geometry, int material, Vector3 centre, Vector3 size, float bevel)
        {
            float halfWidth = size.x * .5f, bottom = centre.y - size.y * .5f, top = centre.y + size.y * .5f;
            var rear = Section(centre.z - size.z * .5f, halfWidth, bottom, top, bevel, bevel);
            var front = Section(centre.z + size.z * .5f, halfWidth, bottom, top, bevel, bevel);
            for (int i = 0; i < rear.Length; i++) { rear[i].x += centre.x; front[i].x += centre.x; }
            Loft(geometry, material, new[] { rear, front });
        }

        private static void Sights(Geometry geometry)
        {
            // Low, tapered blades preserve a clear rear notch without the old
            // three tall cuboids. They do not add renderers or material slots.
            Loft(geometry, Polymer, new[] {
                Section(.081f, .0028f, .0303f, .0358f, .0005f, .0010f),
                Section(.084f, .0031f, .0303f, .0376f, .0005f, .0010f),
                Section(.092f, .0025f, .0303f, .0376f, .0005f, .0008f)
            });
            SmallPrism(geometry, Polymer, new Vector3(0f, .0320f, -.087f), new Vector3(.0210f, .0030f, .0140f), .0006f);
            for (int side = -1; side <= 1; side += 2)
            {
                var rear = Section(-.095f, .0029f, .0320f, .0378f, .0005f, .0010f);
                var front = Section(-.081f, .0025f, .0320f, .0368f, .0005f, .0008f);
                for (int i = 0; i < rear.Length; i++) { rear[i].x += side * .0062f; front[i].x += side * .0062f; }
                Loft(geometry, Polymer, new[] { rear, front });
            }
        }

        // Inspect the actual saved asset through Unity's camera, not a mockup.
        public static void Preview()
        {
            var asset = Resources.Load<GameObject>("AarisWeapons/Authored/Pistol/CompactPistol");
            if (asset == null) throw new InvalidOperationException("BAKE_PISTOL_FIRST");
            string output = Environment.GetEnvironmentVariable("AARIS_PISTOL_PREVIEW_OUTPUT");
            if (string.IsNullOrWhiteSpace(output)) output = "/tmp/aaris-progunplay-qa";
            output = Path.GetFullPath(output);
            if (!output.StartsWith("/tmp/", StringComparison.Ordinal))
                throw new InvalidOperationException("PISTOL_PREVIEW_OUTPUT_MUST_BE_UNDER_TMP");
            Directory.CreateDirectory(output);
            PreviewRenderUtility preview = null;
            RenderTexture previousTarget = RenderTexture.active;
            bool frameOpen = false;
            try
            {
                // The utility owns a separate preview scene and restores the
                // lighting override after every frame. It never edits the
                // user's active scene, even after native-world validation.
                preview = new PreviewRenderUtility();
                GameObject root = preview.InstantiatePrefabInScene(asset);
                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var light = preview.lights[0];
                light.type = LightType.Directional; light.intensity = 2f;
                light.transform.rotation = Quaternion.Euler(38f, -28f, 0f);
                light.color = Color.white;
                preview.lights[1].intensity = 0f;
                preview.ambientColor = new Color(.48f, .50f, .55f);
                var camera = preview.camera;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.12f, .14f, .17f);
                camera.nearClipPlane = .01f; camera.farClipPlane = 5f;
                camera.orthographic = true; camera.orthographicSize = .12f;
                Vector3[] positions = { new Vector3(.4f, .20f, .35f),
                    new Vector3(-.45f, .10f, .02f), new Vector3(.36f, .10f, -.28f) };
                for (int i = 0; i < positions.Length; i++)
                {
                    camera.transform.position = positions[i];
                    camera.transform.LookAt(new Vector3(0f, -.035f, .003f));
                    float pointsToPixels = Mathf.Max(1f, EditorGUIUtility.pixelsPerPoint);
                    preview.BeginPreview(new Rect(0f, 0f, 1024f / pointsToPixels, 768f / pointsToPixels), GUIStyle.none);
                    frameOpen = true;
                    preview.Render(true, false);
                    Texture rendered = preview.EndPreview();
                    frameOpen = false;
                    var target = rendered as RenderTexture;
                    if (target == null) throw new InvalidOperationException("PISTOL_PREVIEW_RENDER_TARGET_MISSING");
                    RenderTexture.active = target;
                    var image = new Texture2D(1024, 768, TextureFormat.RGB24, false);
                    try
                    {
                        image.ReadPixels(new Rect(0, 0, 1024, 768), 0, 0); image.Apply();
                        File.WriteAllBytes(Path.Combine(output, "pistol-" + i + ".png"), image.EncodeToPNG());
                    }
                    finally { Object.DestroyImmediate(image); }
                }
            }
            finally
            {
                try
                {
                    if (preview != null)
                    {
                        try { if (frameOpen) preview.EndPreview(); }
                        finally { preview.Cleanup(); }
                    }
                }
                finally { RenderTexture.active = previousTarget; }
            }
            Debug.Log("AARIS_PISTOL_PREVIEW_PASS views=3 output=" + output);
        }

        [MenuItem("Aaris/Weapons/Bake original compact pistol")]
        public static void Bake()
        {
            BakeAssets();
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        // Composable native entry point: completes its owned asset writes and
        // returns, so the full weapon pipeline can validate before exiting.
        public static void BakeAssets()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("BAKE_REQUIRES_EDIT_MODE");
            var geometry = new Geometry();
            Slide(geometry);
            Frame(geometry);
            Grip(geometry);
            GuardAndTrigger(geometry);
            Muzzle(geometry);
            Sights(geometry);
            Mesh combined = geometry.Build();
            GameObject root = null;
            Scene preview = default(Scene);
            try
            {
                VerifyUnitNormals(combined);
                VerifyTangentsAndTriangles(combined);
                if (Mathf.Abs(combined.bounds.size.z - .235f) > .0001f)
                    throw new InvalidOperationException("PISTOL_PRESENTATION_LENGTH_INVALID");
                EnsureAssetFolder(Folder);
                string meshPath = Folder + "/CompactPistolMesh.asset";
                var saved = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                if (saved == null) { AssetDatabase.CreateAsset(combined, meshPath); saved = combined; combined = null; }
                else { EditorUtility.CopySerialized(combined, saved); EditorUtility.SetDirty(saved); }
                preview = EditorSceneManager.NewPreviewScene();
                root = EditorUtility.CreateGameObjectWithHideFlags("CompactPistol", HideFlags.HideAndDontSave);
                SceneManager.MoveGameObjectToScene(root, preview);
                root.hideFlags = HideFlags.None;
                root.transform.hideFlags = HideFlags.None;
                root.AddComponent<MeshFilter>().sharedMesh = saved;
                Material[] materials = {
                    Finish("Pistol Slide Metal", .55f, .45f),
                    Finish("Pistol Grip Polymer", .015f, .20f)
                };
                root.AddComponent<MeshRenderer>().sharedMaterials = materials;
                // Do not flush unrelated dirty assets (including automatic
                // Editor upgrades) as a side effect of this weapon art bake.
                AssetDatabase.SaveAssetIfDirty(saved);
                foreach (Material material in materials) AssetDatabase.SaveAssetIfDirty(material);
                if (PrefabUtility.SaveAsPrefabAsset(root, Folder + "/CompactPistol.prefab") == null)
                    throw new InvalidOperationException("PISTOL_PREFAB_SAVE_FAILED");
                Debug.Log("AARIS_PISTOL_BAKE_PASS triangles=" + saved.triangles.Length / 3 +
                    " submeshes=" + saved.subMeshCount + " vertices=" + saved.vertexCount);
            }
            finally
            {
                if (root != null) Object.DestroyImmediate(root);
                if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview);
                if (combined != null) Object.DestroyImmediate(combined);
            }
        }

        private static void EnsureAssetFolder(string folder)
        {
            string[] segments = folder.Split('/');
            string current = segments[0];
            for (int i = 1; i < segments.Length; i++)
            {
                string next = current + "/" + segments[i];
                if (!AssetDatabase.IsValidFolder(next) &&
                    string.IsNullOrEmpty(AssetDatabase.CreateFolder(current, segments[i])))
                    throw new InvalidOperationException("PISTOL_ASSET_FOLDER_CREATE_FAILED");
                current = next;
            }
        }
    }
}
#endif
