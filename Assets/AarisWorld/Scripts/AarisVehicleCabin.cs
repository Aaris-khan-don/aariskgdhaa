using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    // The vendor shells have real window cutouts and a steering wheel, but no seats.
    // Build one mesh per fitted cabin profile, in normalized window-bound coordinates.
    internal static class AarisVehicleCabin
    {
        internal static void Add(Transform body, Transform chassis, Bounds windows,
            Mesh mesh, Material material)
        {
            var cabin = new GameObject("Cabin upholstery and dash");
            cabin.layer = body.gameObject.layer;
            Transform local = cabin.transform;
            local.SetParent(chassis, false);
            local.localPosition = windows.center;
            local.localScale = windows.size;
            // The vendor bodies are uniformly scaled, so this retains the measured
            // world fit and follows the cosmetic suspension pivot when driving.
            local.SetParent(body, true);
            cabin.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = cabin.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            var lod = cabin.AddComponent<LODGroup>();
            lod.fadeMode = LODFadeMode.None;
            lod.localReferencePoint = Vector3.zero;
            lod.size = 1f;
            lod.SetLODs(new[] { new LOD(.070f, new Renderer[] { renderer }) });
        }

        internal static Mesh Build(int profile)
        {
            bool pickup = profile == 2;
            float seatZ = pickup ? -.28f : profile == 1 ? .10f : .03f;
            float rearZ = profile == 1 ? -.23f : -.28f;
            float seatTop = pickup ? .065f : .11f;
            float cushionDepth = pickup ? .23f : .15f;
            var mesh = new CabinMesh(pickup ? 9 : 13);
            Color32 liner = new Color32(15, 18, 20, 255);
            Color32 dash = new Color32(23, 25, 26, 255);
            Color32 cloth = new Color32(34, 36, 35, 255);
            Color32 bolster = new Color32(24, 26, 27, 255);
            // Below the glazing, a continuous liner meets the existing sills.
            mesh.Trim(0, -.51f, -.004f, .88f, .105f, .88f, 0, liner);
            mesh.Trim(0, -.41f, .23f, .84f, .11f, .18f, 0, dash);
            mesh.Trim(0, -.377f, .13f, .13f, .15f, .24f, 0, liner);
            // The source body already has a modeled steering wheel.
            for (int side = 0; side < 2; side++)
            {
                float x = side == 0 ? -.258f : .258f;
                mesh.Trim(x, -.308f, seatZ + cushionDepth * .37f, .32f, .125f,
                    cushionDepth, 0, bolster);
                mesh.Trim(x, -.074f, seatZ, .315f, .32f + seatTop,
                    .068f, -.052f, cloth);
                mesh.Trim(x, seatTop + .077f, seatZ - .030f, .18f, .15f,
                    .053f, -.012f, bolster);
            }
            if (!pickup)
            {
                mesh.Trim(0, -.14f, rearZ, .73f, .36f, .078f, -.047f, cloth);
                mesh.Trim(0, -.343f, rearZ + .10f, .73f, .13f, .20f, 0, bolster);
                mesh.Trim(-.253f, .111f, rearZ - .021f, .16f, .126f, .047f, 0, bolster);
                mesh.Trim(.253f, .111f, rearZ - .021f, .16f, .126f, .047f, 0, bolster);
            }
            return mesh.Finish();
        }

        private sealed class CabinMesh
        {
            private readonly Vector3[] vertices;
            private readonly Color32[] colours;
            private readonly ushort[] indices;
            private int vertexCount, indexCount;

            internal CabinMesh(int trimCount)
            {
                // Each trim has four octagonal rings, three strips of eight
                // quads and two caps of six triangles. Even the four-seat
                // cabin has only 416 vertices, so use the native 16-bit format.
                vertices = new Vector3[trimCount * 4 * 8];
                colours = new Color32[vertices.Length];
                indices = new ushort[trimCount * (3 * 8 * 2 + 2 * 6) * 3];
            }

            // Chamfered upholstery, with tilted backrests and no separate trim submeshes.
            internal void Trim(float x, float y, float z, float width, float height,
                float depth, float tilt, Color32 tint)
            {
                int first = vertexCount;
                float halfX = width * .5f, halfY = height * .5f, halfZ = depth * .5f;
                float cornerX = Mathf.Min(halfX * .24f, .045f);
                float cornerZ = halfZ * .33f;
                float crown = Mathf.Min(height * .22f, .056f);
                for (int level = 0; level < 4; level++)
                {
                    bool narrow = level == 0 || level == 3;
                    float ringY = level > 1 ? halfY : -halfY;
                    if (!narrow) ringY += level == 1 ? crown : -crown;
                    float ringX = halfX - (narrow ? cornerX * .46f : 0f);
                    float ringZ = halfZ - (narrow ? cornerZ * .57f : 0f);
                    float dz = tilt * Mathf.InverseLerp(-halfY, halfY, ringY);
                    Ring(x, y + ringY, z + dz, ringX, ringZ, cornerX, cornerZ, tint);
                    if (level == 0) continue;
                    int low = first + (level - 1) * 8, high = low + 8;
                    for (int i = 0; i < 8; i++)
                    {
                        int next = (i + 1) % 8;
                        Face(low + i, high + i, low + next);
                        Face(low + next, high + i, high + next);
                    }
                }
                for (int i = 1; i < 7; i++)
                {
                    Face(first, first + i, first + i + 1);
                    Face(first + 24, first + 25 + i, first + 24 + i);
                }
            }

            private void Ring(float x, float y, float z, float hx, float hz,
                float cx, float cz, Color32 tint)
            {
                vertices[vertexCount++] = new Vector3(x - hx + cx, y, z - hz);
                vertices[vertexCount++] = new Vector3(x + hx - cx, y, z - hz);
                vertices[vertexCount++] = new Vector3(x + hx, y, z - hz + cz);
                vertices[vertexCount++] = new Vector3(x + hx, y, z + hz - cz);
                vertices[vertexCount++] = new Vector3(x + hx - cx, y, z + hz);
                vertices[vertexCount++] = new Vector3(x - hx + cx, y, z + hz);
                vertices[vertexCount++] = new Vector3(x - hx, y, z + hz - cz);
                vertices[vertexCount++] = new Vector3(x - hx, y, z - hz + cz);
                for (int i = vertexCount - 8; i < vertexCount; i++) colours[i] = tint;
            }

            private void Face(int a, int b, int c)
            {
                indices[indexCount++] = (ushort)a;
                indices[indexCount++] = (ushort)b;
                indices[indexCount++] = (ushort)c;
            }

            internal Mesh Finish()
            {
                if (vertexCount != vertices.Length || indexCount != indices.Length)
                    throw new System.InvalidOperationException("Vehicle cabin topology does not match its buffers");
                var mesh = new Mesh { name = "Aaris shared road car cabin" };
                mesh.SetVertices(vertices);
                mesh.SetColors(colours);
                mesh.SetIndices(indices, MeshTopology.Triangles, 0);
                mesh.RecalculateNormals();
                mesh.UploadMeshData(true);
                return mesh;
            }
        }
    }
}
