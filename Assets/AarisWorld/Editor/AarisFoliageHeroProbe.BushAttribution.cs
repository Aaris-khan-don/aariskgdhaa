#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisFoliageHeroProbe
    {
        // Read-only native diagnosis of the CURRENT saved tactical mesh. Invoke
        // without -quit; the existing asynchronous runner performs final cleanup.
        // No source mesh/material/placement is rewritten or imported by this probe.
        public static void BushClusterAttribution()
        {
            try
            {
                Open(); SetupCamera();
                captureSteps = BushClusterAttributionSteps().GetEnumerator();
                nextCapture = EditorApplication.timeSinceStartup + .15;
                EditorApplication.update += CaptureUpdate;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                StopCapturing(2);
            }
        }

        sealed class BushAttributionGroup
        {
            internal int index;
            internal int[] vertices, alone, omitted;
            internal Bounds bounds;
        }

        sealed class BushAttributionMeasurement
        {
            internal BushAttributionGroup group;
            internal int standaloneVisible, omittedVisible, gainedPixels, lostPixels;
        }

        static IEnumerable<object> BushClusterAttributionSteps()
        {
            string runOutput = output;
            string oldContext = captureContext;
            string normalizedOutput = Path.GetFullPath(runOutput);
            if (!normalizedOutput.StartsWith("/tmp/", StringComparison.Ordinal))
                throw new InvalidOperationException("Cluster attribution output must remain below /tmp");
            var scatter = UnityEngine.Object.FindFirstObjectByType<AarisTacticalBushScatter>();
            if (scatter == null || !scatter.isActiveAndEnabled)
                throw new InvalidOperationException("Saved tactical scatter is missing or disabled");
            const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo meshField = typeof(AarisTacticalBushScatter).GetField("mesh", privateInstance);
            FieldInfo bushesField = typeof(AarisTacticalBushScatter).GetField("bushes", privateInstance);
            FieldInfo materialField = typeof(AarisTacticalBushScatter).GetField("material", privateInstance);
            if (meshField == null || bushesField == null || materialField == null)
                throw new InvalidOperationException("Production scatter inspection fields changed");
            Mesh savedMesh = meshField.GetValue(scatter) as Mesh;
            Material savedMaterial = materialField.GetValue(scatter) as Material;
            if (savedMesh == null || !savedMesh.isReadable || savedMesh.subMeshCount != 1 ||
                savedMesh.vertexCount != 284 || savedMesh.GetTopology(0) != MeshTopology.Triangles ||
                savedMesh.GetIndexCount(0) != 819 || AssetDatabase.GetAssetPath(savedMesh) != TacticalMesh ||
                savedMaterial == null || AssetDatabase.GetAssetPath(savedMaterial) != TacticalMaterial)
                throw new InvalidOperationException("Native tactical mesh/material topology or binding changed");
            Vector3 point = InspectPlacement(ReadPlacements());
            Array originalBushes = bushesField.GetValue(scatter) as Array;
            if (originalBushes == null || originalBushes.Length != measuredPlacements.Length)
                throw new InvalidOperationException("Production scatter did not load all authored bushes");
            Type bushType = originalBushes.GetType().GetElementType();
            FieldInfo matrixField = bushType.GetField("matrix", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (matrixField == null) throw new InvalidOperationException("Native bush matrix field changed");
            Array oneBush = Array.CreateInstance(bushType, 1);
            int matches = 0;
            foreach (object bush in originalBushes)
            {
                Matrix4x4 matrix = (Matrix4x4)matrixField.GetValue(bush);
                if ((matrix.MultiplyPoint3x4(Vector3.zero) - point).sqrMagnitude < .000001f)
                {
                    oneBush.SetValue(bush, 0);
                    matches++;
                }
            }
            if (matches != 1) throw new InvalidOperationException("Selected saved bush is not unique");
            int[] fullIndices = savedMesh.GetIndices(0);
            BushAttributionGroup[] groups = ConnectedBushGroups(savedMesh.vertices, fullIndices);
            if (groups.Length != 35)
                throw new InvalidOperationException("Expected 35 index-connected tactical groups");
            string[] sourcePaths = { TacticalMesh, TacticalMaterial, PlacementPath };
            var sourceBytes = sourcePaths.ToDictionary(path => path, path => File.ReadAllBytes(
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", path))));
            var context = new List<string>
            {
                "scope=current saved mesh only; four worst previously measured offset/direction combinations",
                "submission=original production RenderMeshInstanced callback; one exact saved instance matrix and bounds",
                "geometry=temporary unsaved clone; vertices/normals/tangents/UVs/bounds unchanged; only triangle index subsets change",
                "material=unchanged original source material; actor=complete native imported crouch rig",
                "interaction=on;inverseRadiusSquared=0.64;actor offset regrounded with native Terrain",
                "resolution=1280x720;fov=65;distance=6;profile=" + captureProfile,
                "wind=live sequential shader clock; full-before/after records endpoint drift, not a guarantee of intermediate extrema",
                "interpretation=standalone occlusion and omission reveal are distinct, overlapping and nonadditive; negative marginal counts retained",
                "all outputs below /tmp; no source asset writes; this probe does not accept a mesh or prove device performance",
                "selectedSavedRoot=" + point.ToString("R"),
                "groups=" + groups.Length, "completedViews=0", "capturesComplete=false"
            };
            foreach (string path in sourcePaths) context.Add("sourceSha256 " + path + "=" + Sha256(sourceBytes[path]));
            string contextPath = Path.Combine(runOutput, "bush-cluster-attribution-context.txt");
            File.WriteAllLines(contextPath, context);
            WriteAttributionGroups(Path.Combine(runOutput, "bush-cluster-groups.csv"), groups);
            var rows = new List<string>
            {
                "case,actor_offset_x,angle,group,vertices,triangles,clear_px,full_before_visible_px,full_after_visible_px,standalone_visible_px,standalone_hidden_px,omitted_visible_px,omission_reveal_vs_before_px,omission_reveal_vs_after_px,gained_vs_full_before_px,lost_vs_full_before_px,full_endpoint_changed_px,standalone_hidden_fraction,omission_reveal_vs_before_fraction,omission_reveal_vs_after_fraction"
            };
            var baselineRows = new List<string>
            {
                "case,actor_offset_x,angle,clear_px,full_before_visible_px,full_after_visible_px,full_before_visible_fraction,full_after_visible_fraction,full_endpoint_changed_px,full_endpoint_changed_fraction"
            };
            Terrain[] terrains = Terrain.activeTerrains;
            bool[] heightmaps = terrains.Select(t => t.drawHeightmap).ToArray();
            bool[] vegetation = terrains.Select(t => t.drawTreesAndFoliage).ToArray();
            Renderer[] background = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None)
                .Where(r => r.enabled && !r.forceRenderingOff).ToArray();
            bool savedScatter = scatter.enabled;
            CameraClearFlags savedClear = camera.clearFlags;
            Color savedBackground = camera.backgroundColor;
            bool savedHdr = camera.allowHDR;
            Vector4 savedInteractor = Shader.GetGlobalVector("_AarisGrassInteractor");
            Mesh workingMesh = null;
            Material actorMask = null;
            GameObject actor = null;
            Mesh actorMesh = null;
            try
            {
                workingMesh = UnityEngine.Object.Instantiate(savedMesh);
                workingMesh.name = "Temporary native tactical cluster attribution";
                workingMesh.hideFlags = HideFlags.HideAndDontSave;
                workingMesh.bounds = savedMesh.bounds;
                Shader maskShader = Shader.Find("Universal Render Pipeline/Unlit");
                if (maskShader == null) throw new InvalidOperationException("Native mask shader unavailable");
                actorMask = new Material(maskShader) { hideFlags = HideFlags.HideAndDontSave };
                actorMask.SetColor("_BaseColor", Color.magenta);
                actorMask.SetTexture("_BaseMap", Texture2D.whiteTexture);
                actorMask.SetFloat("_Cull", 0f);
                foreach (Renderer renderer in background) renderer.forceRenderingOff = true;
                foreach (Terrain terrain in terrains)
                {
                    terrain.drawHeightmap = false;
                    terrain.drawTreesAndFoliage = false;
                }
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.allowHDR = false;
                meshField.SetValue(scatter, workingMesh);
                string[] cases = { "plus-x-angle-0", "plus-x-angle-180", "minus-x-angle-0", "minus-x-angle-180" };
                float[] offsets = { .2f, .2f, -.2f, -.2f };
                int[] angles = { 0, 180, 0, 180 };
                for (int view = 0; view < cases.Length; view++)
                {
                    VerifyAttributionSources();
                    output = Path.Combine(runOutput, cases[view]);
                    Directory.CreateDirectory(output);
                    captureContext = oldContext + ";bush-cluster-attribution;case=" + cases[view] + ";current-source-mesh;interaction-on";
                    Vector3 root = point + Vector3.right * offsets[view];
                    root.y = Height(TerrainAt(root), root);
                    MeshRenderer body = BakeCrouchPose(MakeActor(root), root);
                    actor = body.gameObject;
                    actorMesh = body.GetComponent<MeshFilter>().sharedMesh;
                    actor.hideFlags = HideFlags.HideAndDontSave;
                    actorMesh.hideFlags = HideFlags.HideAndDontSave;
                    body.sharedMaterials = Enumerable.Repeat(actorMask, body.sharedMaterials.Length).ToArray();
                    Shader.SetGlobalVector("_AarisGrassInteractor", new Vector4(root.x, root.y, root.z, .64f));
                    Position(root + Direction(angles[view]) * 6f + Vector3.up * 1.44f,
                        root + Vector3.up * .63f, 65f);
                    scatter.enabled = false;
                    yield return null;
                    Color32[] clear = Render(CoverageWidth, CoverageHeight, "attribution-clear");
                    bool[] actorPixels = clear.Select(IsActor).ToArray();
                    int total = actorPixels.Count(value => value);
                    if (total < 1000) throw new InvalidOperationException("Insufficient native close actor silhouette");
                    workingMesh.SetIndices(fullIndices, MeshTopology.Triangles, 0, false);
                    scatter.enabled = true;
                    bushesField.SetValue(scatter, oneBush);
                    yield return null;
                    Color32[] before = Render(CoverageWidth, CoverageHeight, "attribution-full-before");
                    int fullBefore = AttributionVisible(before, actorPixels);
                    var measures = new List<BushAttributionMeasurement>();
                    foreach (BushAttributionGroup group in groups)
                    {
                        workingMesh.SetIndices(group.alone, MeshTopology.Triangles, 0, false);
                        yield return null;
                        Color32[] alone = Render(CoverageWidth, CoverageHeight, null);
                        int standaloneVisible = AttributionVisible(alone, actorPixels);
                        workingMesh.SetIndices(group.omitted, MeshTopology.Triangles, 0, false);
                        yield return null;
                        Color32[] omitted = Render(CoverageWidth, CoverageHeight, null);
                        int omittedVisible = AttributionVisible(omitted, actorPixels);
                        int gained = 0, lost = 0;
                        for (int pixel = 0; pixel < actorPixels.Length; pixel++)
                        {
                            if (!actorPixels[pixel]) continue;
                            bool wasVisible = IsActor(before[pixel]);
                            bool nowVisible = IsActor(omitted[pixel]);
                            if (!wasVisible && nowVisible) gained++;
                            if (wasVisible && !nowVisible) lost++;
                        }
                        measures.Add(new BushAttributionMeasurement { group = group,
                            standaloneVisible = standaloneVisible, omittedVisible = omittedVisible,
                            gainedPixels = gained, lostPixels = lost });
                        Debug.Log(FormattableString.Invariant(
                            $"AARIS_BUSH_ATTRIBUTION_GROUP case={cases[view]} group={group.index} standaloneHidden={total - standaloneVisible} omissionRevealVsBefore={omittedVisible - fullBefore}"));
                    }
                    workingMesh.SetIndices(fullIndices, MeshTopology.Triangles, 0, false);
                    yield return null;
                    Color32[] after = Render(CoverageWidth, CoverageHeight, "attribution-full-after");
                    int fullAfter = AttributionVisible(after, actorPixels);
                    int changed = 0;
                    for (int pixel = 0; pixel < actorPixels.Length; pixel++)
                        if (actorPixels[pixel] && IsActor(before[pixel]) != IsActor(after[pixel])) changed++;
                    foreach (BushAttributionMeasurement measure in measures)
                    {
                        BushAttributionGroup group = measure.group;
                        rows.Add(FormattableString.Invariant(
                            $"{cases[view]},{offsets[view]:F3},{angles[view]},{group.index},{group.vertices.Length},{group.alone.Length / 3},{total},{fullBefore},{fullAfter},{measure.standaloneVisible},{total - measure.standaloneVisible},{measure.omittedVisible},{measure.omittedVisible - fullBefore},{measure.omittedVisible - fullAfter},{measure.gainedPixels},{measure.lostPixels},{changed},{(double)(total - measure.standaloneVisible) / total:F8},{(double)(measure.omittedVisible - fullBefore) / total:F8},{(double)(measure.omittedVisible - fullAfter) / total:F8}"));
                    }
                    baselineRows.Add(FormattableString.Invariant(
                        $"{cases[view]},{offsets[view]:F3},{angles[view]},{total},{fullBefore},{fullAfter},{(double)fullBefore / total:F8},{(double)fullAfter / total:F8},{changed},{(double)changed / total:F8}"));
                    VerifyAttributionSources();
                    File.WriteAllLines(Path.Combine(runOutput, "bush-cluster-attribution.csv"), rows);
                    File.WriteAllLines(Path.Combine(runOutput, "bush-cluster-attribution-baselines.csv"), baselineRows);
                    context[context.FindIndex(line => line.StartsWith("completedViews=", StringComparison.Ordinal))] = "completedViews=" + (view + 1);
                    File.WriteAllLines(contextPath, context);
                    Debug.Log("AARIS_BUSH_ATTRIBUTION_VIEW_COMPLETE " + baselineRows[baselineRows.Count - 1]);
                    UnityEngine.Object.DestroyImmediate(actor); actor = null;
                    UnityEngine.Object.DestroyImmediate(actorMesh); actorMesh = null;
                }
                VerifyAttributionSources();
                context[context.FindIndex(line => line.StartsWith("capturesComplete=", StringComparison.Ordinal))] = "capturesComplete=true";
                File.WriteAllLines(contextPath, context);
                Debug.Log("AARIS_BUSH_CLUSTER_ATTRIBUTION_COMPLETE views=4 groups=35 rows=140; no geometry acceptance is implied");
            }
            finally
            {
                output = runOutput;
                captureContext = oldContext;
                if (camera != null)
                {
                    camera.clearFlags = savedClear;
                    camera.backgroundColor = savedBackground;
                    camera.allowHDR = savedHdr;
                }
                Shader.SetGlobalVector("_AarisGrassInteractor", savedInteractor);
                for (int index = 0; index < terrains.Length; index++)
                {
                    if (terrains[index] == null) continue;
                    terrains[index].drawHeightmap = heightmaps[index];
                    terrains[index].drawTreesAndFoliage = vegetation[index];
                }
                foreach (Renderer renderer in background)
                    if (renderer != null) renderer.forceRenderingOff = false;
                if (scatter != null)
                {
                    scatter.enabled = false;
                    meshField.SetValue(scatter, savedMesh);
                    materialField.SetValue(scatter, savedMaterial);
                    scatter.enabled = savedScatter;
                    if (savedScatter) bushesField.SetValue(scatter, originalBushes);
                }
                if (actor != null) UnityEngine.Object.DestroyImmediate(actor);
                if (actorMesh != null) UnityEngine.Object.DestroyImmediate(actorMesh);
                if (actorMask != null) UnityEngine.Object.DestroyImmediate(actorMask);
                if (workingMesh != null) UnityEngine.Object.DestroyImmediate(workingMesh);
            }

            void VerifyAttributionSources()
            {
                foreach (string path in sourcePaths)
                    if (!File.ReadAllBytes(Path.GetFullPath(Path.Combine(Application.dataPath, "..", path))).SequenceEqual(sourceBytes[path]))
                        throw new InvalidOperationException("Source changed during read-only cluster attribution: " + path);
            }
        }

        static int AttributionVisible(Color32[] pixels, bool[] actorPixels)
        {
            if (pixels.Length != actorPixels.Length) throw new InvalidOperationException("Mask dimensions changed");
            int visible = 0;
            for (int pixel = 0; pixel < pixels.Length; pixel++)
                if (actorPixels[pixel] && IsActor(pixels[pixel])) visible++;
            return visible;
        }

        static BushAttributionGroup[] ConnectedBushGroups(Vector3[] vertices, int[] indices)
        {
            int[] parent = Enumerable.Range(0, vertices.Length).ToArray();
            int Find(int value)
            {
                while (parent[value] != value) { parent[value] = parent[parent[value]]; value = parent[value]; }
                return value;
            }
            if (indices.Length % 3 != 0 || indices.Any(index => index < 0 || index >= vertices.Length))
                throw new InvalidOperationException("Invalid triangle topology");
            for (int index = 0; index < indices.Length; index += 3)
            {
                parent[Find(indices[index + 1])] = Find(indices[index]);
                parent[Find(indices[index + 2])] = Find(indices[index]);
            }
            int[][] components = Enumerable.Range(0, vertices.Length).GroupBy(Find)
                .Select(group => group.OrderBy(index => index).ToArray()).OrderBy(group => group[0]).ToArray();
            var result = new List<BushAttributionGroup>();
            for (int number = 0; number < components.Length; number++)
            {
                int[] component = components[number];
                var members = new HashSet<int>(component);
                var alone = new List<int>();
                var omitted = new List<int>();
                for (int index = 0; index < indices.Length; index += 3)
                {
                    bool belongs = members.Contains(indices[index]);
                    if (members.Contains(indices[index + 1]) != belongs || members.Contains(indices[index + 2]) != belongs)
                        throw new InvalidOperationException("Triangle crossed supposedly connected groups");
                    List<int> target = belongs ? alone : omitted;
                    target.Add(indices[index]); target.Add(indices[index + 1]); target.Add(indices[index + 2]);
                }
                if (alone.Count == 0 || omitted.Count == 0)
                    throw new InvalidOperationException("Empty attribution component or omission");
                Bounds bounds = new Bounds(vertices[component[0]], Vector3.zero);
                foreach (int index in component) bounds.Encapsulate(vertices[index]);
                result.Add(new BushAttributionGroup { index = number, vertices = component,
                    alone = alone.ToArray(), omitted = omitted.ToArray(), bounds = bounds });
            }
            if (result.Sum(group => group.alone.Length) != indices.Length)
                throw new InvalidOperationException("Component indices do not partition the source mesh");
            return result.ToArray();
        }

        static void WriteAttributionGroups(string path, BushAttributionGroup[] groups)
        {
            var rows = new List<string>
            {
                "group,first_vertex,vertices,triangles,min_x,min_y,min_z,max_x,max_y,max_z,vertex_indices"
            };
            foreach (BushAttributionGroup group in groups)
            {
                Vector3 min = group.bounds.min, max = group.bounds.max;
                rows.Add(FormattableString.Invariant(
                    $"{group.index},{group.vertices[0]},{group.vertices.Length},{group.alone.Length / 3},{min.x:R},{min.y:R},{min.z:R},{max.x:R},{max.y:R},{max.z:R},{string.Join(";", group.vertices)}"));
            }
            File.WriteAllLines(path, rows);
        }
    }
}
#endif
