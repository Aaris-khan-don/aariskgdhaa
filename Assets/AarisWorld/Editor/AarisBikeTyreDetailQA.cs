#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    public static class AarisBikeTyreDetailQA
    {
        const string Folder = "Assets/Resources/AarisVehicles/Authored/";
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        [Serializable] sealed class MeshEvidence
        {
            public string model;
            public int materialSlots, tyreTriangles, tyreVertices, invalidFrames;
            public float maximumNormalTangentDot, minimumNormalLength = 2f, maximumNormalLength, minimumTangentLength = 2f, maximumTangentLength;
        }
        [Serializable] sealed class Report
        {
            public string result = "FAIL", unity, textureFormat;
            public string scope = "Native imported bike tyre UV/tangent and production shared-material binding checks. Editor texture memory is reported; handset performance and GPU draw counts are not measured.";
            public int textureWidth, textureHeight, mipCount;
            public long nativeEditorTextureBytes;
            public bool importedNormalMap, runtimeNormalMapBound, runtimeKeywordEnabled, runtimeAssetsReleased;
            public List<MeshEvidence> meshes = new List<MeshEvidence>();
            public List<string> errors = new List<string>();
        }
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        static void CheckImportedMesh(string model, int slots, Report report)
        {
            string path = Folder + model + ".obj";
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            Need(importer != null && importer.importTangents == ModelImporterTangents.CalculateMikk &&
                importer.importNormals == ModelImporterNormals.Import && !importer.isReadable, "Bike normal/tangent import contract is incorrect");
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(path); Need(source != null, "Bike model did not import");
            var row = new MeshEvidence { model = model }; report.meshes.Add(row);
            foreach (MeshFilter filter in source.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh; Need(mesh != null, "Bike mesh is missing");
                var renderer = filter.GetComponent<MeshRenderer>(); Need(renderer != null, "Bike renderer is missing");
                Material[] materials = renderer.sharedMaterials; row.materialSlots += materials.Length;
                Need(materials.Length == mesh.subMeshCount, "Bike slot count differs from imported submeshes");
                using (Mesh.MeshDataArray snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh))
                using (var normals = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp))
                using (var tangents = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp))
                using (var uvs = new NativeArray<Vector2>(mesh.vertexCount, Allocator.Temp))
                {
                    snapshot[0].GetNormals(normals); snapshot[0].GetTangents(tangents); snapshot[0].GetUVs(0, uvs);
                    var used = new HashSet<int>();
                    for (int sub = 0; sub < mesh.subMeshCount; sub++)
                    {
                        if (materials[sub] == null || materials[sub].name.IndexOf("Tyre", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        using (var indices = new NativeArray<int>(snapshot[0].GetSubMesh(sub).indexCount, Allocator.Temp))
                        {
                            snapshot[0].GetIndices(indices, sub, true); row.tyreTriangles += indices.Length / 3;
                            for (int i = 0; i < indices.Length; i += 3)
                            {
                                Vector2 a = uvs[indices[i]], b = uvs[indices[i + 1]], c = uvs[indices[i + 2]];
                                float determinant = (b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
                                Need(Finite(determinant) && Mathf.Abs(determinant) > 1e-6f, "Imported tyre UV triangle collapsed");
                                Need(Mathf.Max(a.y,Mathf.Max(b.y,c.y))-Mathf.Min(a.y,Mathf.Min(b.y,c.y)) < .43f,
                                    "Imported tyre UV seam stretches the full circumference");
                                used.Add(indices[i]); used.Add(indices[i + 1]); used.Add(indices[i + 2]);
                            }
                        }
                    }
                    foreach (int index in used)
                    {
                        Vector3 n = normals[index]; Vector4 t = tangents[index]; Vector3 xyz = new Vector3(t.x,t.y,t.z);
                        float normalLength = n.magnitude, length = xyz.magnitude, alignment = Mathf.Abs(Vector3.Dot(n.normalized,xyz.normalized));
                        row.minimumNormalLength = Mathf.Min(row.minimumNormalLength,normalLength);
                        row.maximumNormalLength = Mathf.Max(row.maximumNormalLength,normalLength);
                        row.minimumTangentLength = Mathf.Min(row.minimumTangentLength,length);
                        row.maximumTangentLength = Mathf.Max(row.maximumTangentLength,length);
                        row.maximumNormalTangentDot = Mathf.Max(row.maximumNormalTangentDot,alignment);
                        if (!Finite(normalLength) || normalLength < .95f || normalLength > 1.05f ||
                            !Finite(length) || length < .95f || length > 1.05f || !Finite(alignment) || alignment > .035f ||
                            !Finite(t.w) || Mathf.Abs(Mathf.Abs(t.w)-1f) > .01f) row.invalidFrames++;
                    }
                    row.tyreVertices += used.Count;
                }
            }
            Need(row.materialSlots == slots && row.tyreTriangles > 0 && row.tyreVertices > 0 && row.invalidFrames == 0,
                "Imported bike tyre has missing/invalid tangent frames or changed material slots: " + model);
        }

        static void CheckRuntimeMaterial(Texture2D normal, Report report)
        {
            var host = new GameObject("Bike tyre material QA"); var factory = host.AddComponent<AarisRoadsideBikeScenery>();
            var owned = new HashSet<Material>();
            try
            {
                typeof(AarisRoadsideBikeScenery).GetMethod("SetupMaterials", Private).Invoke(factory,null);
                var surfaces = (Material[])typeof(AarisRoadsideBikeScenery).GetField("surfaces",Private).GetValue(factory);
                Need(surfaces.Length == 8 && surfaces[1] != null, "Production bike material palette did not build");
                report.runtimeNormalMapBound = surfaces[1].GetTexture("_BumpMap") == normal;
                report.runtimeKeywordEnabled = surfaces[1].IsKeywordEnabled("_NORMALMAP");
                Need(report.runtimeNormalMapBound && report.runtimeKeywordEnabled && Mathf.Abs(surfaces[1].GetFloat("_BumpScale")-.85f)<.0001f,
                    "Production shared tyre material does not use the imported normal tile");
                for (int i=0;i<surfaces.Length;i++) if (i!=1)
                    Need(!surfaces[i].IsKeywordEnabled("_NORMALMAP"), "Tyre detail changed another bike surface");
            }
            finally
            {
                foreach (string field in new[] { "surfaces", "paintVariants" })
                {
                    var values = (Material[])typeof(AarisRoadsideBikeScenery).GetField(field,Private).GetValue(factory);
                    foreach (Material value in values) if (value!=null && !EditorUtility.IsPersistent(value)) owned.Add(value);
                    Array.Clear(values,0,values.Length);
                }
                Object.DestroyImmediate(host); foreach (Material value in owned) if (value!=null) Object.DestroyImmediate(value);
                report.runtimeAssetsReleased = true;
            }
        }

        public static void RunBatch()
        {
            Need(Application.isBatchMode, "Use a native batch Editor for tyre evidence");
            string directory = Environment.GetEnvironmentVariable("AARIS_BIKE_TYRE_QA_DIR");
            Need(!string.IsNullOrWhiteSpace(directory) && Path.GetFullPath(directory).StartsWith("/tmp/",StringComparison.Ordinal), "Set a private /tmp evidence directory");
            var report = new Report { unity = Application.unityVersion }; int exit = 1;
            try
            {
                string path = Folder + "AarisRoadBikeTyreNormal.png";
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                Need(importer!=null && texture!=null && importer.textureType==TextureImporterType.NormalMap &&
                    !importer.sRGBTexture && importer.mipmapEnabled && !importer.isReadable &&
                    importer.wrapModeU==TextureWrapMode.Clamp && importer.wrapModeV==TextureWrapMode.Repeat,
                    "Bike normal texture import contract is incorrect");
                report.importedNormalMap = true; report.textureWidth=texture.width; report.textureHeight=texture.height;
                report.mipCount=texture.mipmapCount; report.textureFormat=texture.format.ToString();
                report.nativeEditorTextureBytes=UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(texture);
                Need(texture.width==64 && texture.height==256 && texture.mipmapCount>1,"Normal tile size/mip budget changed");
                CheckImportedMesh("AarisRoadBike",8,report); CheckImportedMesh("AarisRoadBike_LOD1",4,report);
                CheckRuntimeMaterial(texture,report); report.result="PASS"; exit=0;
            }
            catch(Exception error) { report.errors.Add(error.GetBaseException().ToString()); }
            Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory,"bike-tyre-native-evidence.json"),JsonUtility.ToJson(report,true));
            Debug.Log("AARIS_BIKE_TYRE_NATIVE_"+report.result); EditorApplication.Exit(exit);
        }
    }
}
#endif
