#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Aaris.MapReview.Editor
{
    public static partial class AarisFoliageHeroProbe
    {
        const string PlacementPath = "Assets/AarisWorld/Generated/TacticalBushPlacements.bytes";
        const string TacticalMaterial = "Assets/AarisWorld/Generated/TacticalBush.mat";
        const string TacticalMesh = "Assets/TerrainDemoScene_URP/Prefabs/Details/Models/TacticalBush.asset";
        const int CoverageWidth = 1280;
        const int CoverageHeight = 720;
        const float GroundingSink = .032f;
        const float MaximumGroundingCorrection = .25f;
        static Placement[] measuredPlacements;
        static IEnumerator<object> captureSteps;
        static double nextCapture;

        readonly struct Placement
        {
            internal readonly Vector3 point, centre, halfSize;
            internal readonly Quaternion rotation;
            internal Placement(Vector3 point, float width, float height, float yaw, Bounds bounds)
            {
                this.point = point;
                rotation = Quaternion.Euler(0f, yaw, 0f);
                Vector3 scale = new Vector3(width, height, width);
                centre = point + rotation * Vector3.Scale(bounds.center, scale);
                halfSize = Vector3.Scale(bounds.extents, scale);
            }
        }

        public static void CandidateBushOnly()
        {
            try
            {
                Open(); SetupCamera();
                captureSteps = CandidateSteps().GetEnumerator();
                EditorApplication.update += CaptureUpdate;
            }
            catch { CleanupProbe(); throw; }
        }

        public static void ScopeAndFullRig()
        {
            try
            {
                Open(); SetupCamera();
                captureSteps = FullRigSteps().GetEnumerator();
                EditorApplication.update += CaptureUpdate;
            }
            catch { CleanupProbe(); throw; }
        }

        // One scene/camera/profile for three actual player positions. Invoke
        // without -quit: the normal asynchronous runner exits after cleanup.
        public static void ContactCoverageSuite()
        {
            try
            {
                Open(); SetupCamera();
                captureSteps = ContactCoverageSteps().GetEnumerator();
                nextCapture = EditorApplication.timeSinceStartup + .15;
                EditorApplication.update += CaptureUpdate;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                StopCapturing(2);
            }
        }

        static IEnumerable<object> ContactCoverageSteps()
        {
            string suiteOutput = output;
            string priorContext = captureContext;
            string[] controlledEnvironment =
            {
                "AARIS_FOLIAGE_OUTPUT", "AARIS_BUSH_PLAYER_INTERACTION", "AARIS_BUSH_MASKS_ONLY",
                "AARIS_BUSH_SKIP_TREE_FOLLOWUP", "AARIS_BUSH_ACTOR_OFFSET_X", "AARIS_BUSH_ACTOR_OFFSET_Z",
                "AARIS_BUSH_CLOSE_ONLY", "AARIS_BUSH_ALPHA_CUTOFF", "AARIS_BUSH_FADE_START", "AARIS_BUSH_FADE_END"
            };
            var previousEnvironment = controlledEnvironment.ToDictionary(name => name, Environment.GetEnvironmentVariable);
            var aggregate = new List<string>();
            var summaries = new List<string>
            {
                "case,actor_offset_x,near_views,far_views,mean_visible,min_visible,max_visible,minimum_clear_pixels"
            };
            var context = new List<string>
            {
                "scope=one Open; one native camera; same exact saved bush and original production material for all cases",
                "caseOrder=center(with far scope sweep),x-plus-0p2(close),x-minus-0p2(close)",
                "playerInteraction=on;maskFramesOnly=true;actorOffsetZ=0",
                "diagnosticAlphaAndDistanceOverrides=cleared temporarily; no source material/mesh/placement writes",
                "wind=existing live shader clock; sequential cases are not a frozen-wind simultaneous capture",
                "captureProfile=" + captureProfile, "completedCases=0", "capturesComplete=false"
            };
            try
            {
                var scatter = UnityEngine.Object.FindFirstObjectByType<AarisTacticalBushScatter>();
                if (scatter == null || !scatter.isActiveAndEnabled)
                    throw new InvalidOperationException("Saved tactical bush scene binding is missing");
                Vector3 point = InspectPlacement(ReadPlacements());
                Material material = AssetDatabase.LoadAssetAtPath<Material>(TacticalMaterial);
                if (material == null) throw new InvalidOperationException("Production tactical material is missing");
                bool hasFlexibility = material.HasProperty("_AarisContactFlexibility");
                context.Add("contactFlexibilityPropertyPresent=" + hasFlexibility);
                context.Add("contactFlexibility=" + (hasFlexibility ? material.GetFloat("_AarisContactFlexibility") : 1f)
                    .ToString("R", CultureInfo.InvariantCulture));
                context.Add("selectedSavedRoot=" + point.ToString("R"));
                string[] sourcePaths = { TacticalMesh, TacticalMaterial, PlacementPath };
                var originalSources = sourcePaths.ToDictionary(path => path, path =>
                    File.ReadAllBytes(Path.GetFullPath(Path.Combine(Application.dataPath, "..", path))));
                foreach (string path in sourcePaths) context.Add("sourceSha256 " + path + "=" + Sha256(originalSources[path]));
                if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline)
                {
                    context.Add("pipelineMSAA=" + pipeline.msaaSampleCount);
                    context.Add("mainShadowAtlas=" + pipeline.mainLightShadowmapResolution);
                    context.Add("renderScale=" + pipeline.renderScale.ToString("R", CultureInfo.InvariantCulture));
                }
                File.WriteAllLines(Path.Combine(suiteOutput, "contact-coverage-suite-context.txt"), context);
                Environment.SetEnvironmentVariable("AARIS_BUSH_PLAYER_INTERACTION", "1");
                Environment.SetEnvironmentVariable("AARIS_BUSH_MASKS_ONLY", "1");
                Environment.SetEnvironmentVariable("AARIS_BUSH_SKIP_TREE_FOLLOWUP", "1");
                Environment.SetEnvironmentVariable("AARIS_BUSH_ACTOR_OFFSET_Z", "0");
                foreach (string name in new[] { "AARIS_BUSH_ALPHA_CUTOFF", "AARIS_BUSH_FADE_START", "AARIS_BUSH_FADE_END" })
                    Environment.SetEnvironmentVariable(name, null);
                string[] names = { "center", "x-plus-0p2", "x-minus-0p2" };
                float[] offsets = { 0f, .2f, -.2f };
                string expectedHeader = null;
                for (int i = 0; i < names.Length; i++)
                {
                    VerifySources();
                    output = Path.Combine(suiteOutput, names[i]);
                    Directory.CreateDirectory(output);
                    Environment.SetEnvironmentVariable("AARIS_FOLIAGE_OUTPUT", output);
                    Environment.SetEnvironmentVariable("AARIS_BUSH_ACTOR_OFFSET_X", offsets[i].ToString("R", CultureInfo.InvariantCulture));
                    Environment.SetEnvironmentVariable("AARIS_BUSH_CLOSE_ONLY", i == 0 ? "0" : "1");
                    captureContext = priorContext + ";contact-coverage-suite;case=" + names[i] + ";same-native-bush;interaction-on";
                    Debug.Log("AARIS_CONTACT_COVERAGE_CASE_BEGIN " + names[i]);
                    foreach (object step in CandidateBushFrames(scatter, point, true)) yield return step;
                    VerifySources();
                    string[] lines = File.ReadAllLines(Path.Combine(output, "bush-coverage.csv"));
                    int expectedRows = i == 0 ? 19 : 8;
                    if (lines.Length != expectedRows + 1)
                        throw new InvalidOperationException("Incomplete coverage case " + names[i]);
                    if (expectedHeader == null)
                    {
                        expectedHeader = lines[0];
                        aggregate.Add("case," + expectedHeader);
                    }
                    else if (lines[0] != expectedHeader)
                        throw new InvalidOperationException("Coverage CSV schema changed between cases");
                    var fractions = new List<double>();
                    int minimumClear = int.MaxValue;
                    foreach (string line in lines.Skip(1))
                    {
                        aggregate.Add(names[i] + "," + line);
                        string[] fields = line.Split(',');
                        if (fields[0] != "6") continue;
                        int clear = int.Parse(fields[5], CultureInfo.InvariantCulture);
                        int visible = int.Parse(fields[6], CultureInfo.InvariantCulture);
                        if (clear <= 0) throw new InvalidOperationException("Empty close silhouette in " + names[i]);
                        fractions.Add((double)visible / clear);
                        minimumClear = Mathf.Min(minimumClear, clear);
                    }
                    if (fractions.Count != 8) throw new InvalidOperationException("Eight close views are required for " + names[i]);
                    summaries.Add(FormattableString.Invariant(
                        $"{names[i]},{offsets[i]:F3},8,{expectedRows - 8},{fractions.Average():F6},{fractions.Min():F6},{fractions.Max():F6},{minimumClear}"));
                    File.WriteAllLines(Path.Combine(suiteOutput, "contact-coverage-suite.csv"), aggregate);
                    File.WriteAllLines(Path.Combine(suiteOutput, "contact-coverage-suite-summary.csv"), summaries);
                    context.Add("caseCompleted=" + names[i]);
                    context[context.FindIndex(line => line.StartsWith("completedCases=", StringComparison.Ordinal))] = "completedCases=" + (i + 1);
                    File.WriteAllLines(Path.Combine(suiteOutput, "contact-coverage-suite-context.txt"), context);
                    Debug.Log("AARIS_CONTACT_COVERAGE_CASE_COMPLETE " + summaries[summaries.Count - 1]);
                }
                context[context.FindIndex(line => line.StartsWith("capturesComplete=", StringComparison.Ordinal))] = "capturesComplete=true";
                File.WriteAllLines(Path.Combine(suiteOutput, "contact-coverage-suite-context.txt"), context);
                Debug.Log("AARIS_CONTACT_COVERAGE_SUITE_COMPLETE cases=3 rows=35; range and pictures require critic review, no automatic50/50 acceptance");

                void VerifySources()
                {
                    foreach (string path in sourcePaths)
                        if (!File.ReadAllBytes(Path.GetFullPath(Path.Combine(Application.dataPath, "..", path))).SequenceEqual(originalSources[path]))
                            throw new InvalidOperationException("Production source changed during the coverage suite: " + path);
                }
            }
            finally
            {
                output = suiteOutput;
                captureContext = priorContext;
                foreach (KeyValuePair<string, string> setting in previousEnvironment)
                    Environment.SetEnvironmentVariable(setting.Key, setting.Value);
            }
        }

        public static void CheckFinalTerrainShader()
        {
            try
            {
                Open(); SetupCamera();
                AssetDatabase.ImportAsset("Assets/TerrainDemoScene_URP/ShaderGraphs/TerrainGrass.shadergraph",
                    ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                TerrainGrassVariants();
                captureSteps = RecheckShaderRender().GetEnumerator();
                EditorApplication.update += CaptureUpdate;
            }
            catch { CleanupProbe(); throw; }
        }

        static IEnumerable<object> RecheckShaderRender()
        {
            var root = InspectPlacement(ReadPlacements());
            root.y = Height(TerrainAt(root), root);
            View("bush-field", root + new Vector3(-18f, 7f, -22f), root, 56f);
            yield return null;
            var inside = root + Vector3.right * .20f;
            var forward = Direction(135);
            Shader.SetGlobalVector("_AarisGrassInteractor", new Vector4(inside.x, inside.y, inside.z, .64f));
            View("bush-inside-crouch", inside + Vector3.up * .94f,
                inside + forward * 6f + Vector3.up * .94f, 65f);
            Shader.SetGlobalVector("_AarisGrassInteractor", Vector4.zero);
            yield return null;
        }

        static void CaptureUpdate()
        {
            if (EditorApplication.timeSinceStartup < nextCapture) return;
            try
            {
                if (captureSteps.MoveNext())
                {
                    nextCapture = EditorApplication.timeSinceStartup + .15;
                    EditorApplication.QueuePlayerLoopUpdate();
                    return;
                }
                StopCapturing(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                StopCapturing(2);
            }
        }

        static void StopCapturing(int exitCode)
        {
            EditorApplication.update -= CaptureUpdate;
            try { captureSteps?.Dispose(); }
            finally
            {
                captureSteps = null;
                CleanupProbe();
                if (Application.isBatchMode) EditorApplication.Exit(exitCode);
            }
        }

        static IEnumerable<object> CandidateSteps()
        {
            var scatter = UnityEngine.Object.FindFirstObjectByType<AarisTacticalBushScatter>();
            if (scatter == null || !scatter.isActiveAndEnabled)
                throw new InvalidOperationException("Saved tactical bush scene binding is missing");
            var sites = ReadPlacements();
            var root = InspectPlacement(sites);
            foreach (var step in CandidateBushFrames(scatter, root)) yield return step;
            if (Environment.GetEnvironmentVariable("AARIS_BUSH_MASKS_ONLY") == "1" ||
                Environment.GetEnvironmentVariable("AARIS_BUSH_SKIP_TREE_FOLLOWUP") == "1")
            {
                Debug.Log("AARIS_BUSH_TREE_FOLLOWUP_SKIPPED scope=bush-probe-only; separate Hero photographs and native shader QA are required");
                yield break;
            }
            foreach (var step in FollowUpTree()) yield return step;
            TerrainGrassVariants();
        }

        static IEnumerable<object> FullRigSteps()
        {
            var scatter = UnityEngine.Object.FindFirstObjectByType<AarisTacticalBushScatter>();
            var root = InspectPlacement(ReadPlacements());
            foreach (var step in CandidateBushFrames(scatter, root, true)) yield return step;
        }

        static IEnumerable<object> FollowUpTree()
        {
            var root = new Vector3(417.577f, 0f, -350.023f);
            var tile = TerrainAt(root);
            root.y = Height(tile, root);
            var eye = root + new Vector3(2.6f, 1.25f, -1.5f);
            var canopy = root + Vector3.up * 15f;
            View("hero-side", root + new Vector3(-9f, 12f, .8f), root + Vector3.up * 11.2f, 43f);
            yield return null;
            View("hero-under", eye, canopy, 82f);
            yield return null;
            View("hero-root-slope", root + new Vector3(2.2f, 1.2f, -3.2f), root + Vector3.up * .26f, 57f);
            yield return null;
            var terrains = Terrain.activeTerrains;
            bool[] foliage = terrains.Select(t => t.drawTreesAndFoliage).ToArray();
            GameObject solo = null;
            try
            {
                foreach (var terrain in terrains) terrain.drawTreesAndFoliage = false;
                View("hero-under-terrain-foliage-off", eye, canopy, 82f);
                yield return null;
                var data = tile.terrainData;
                var origin = tile.GetPosition();
                var painted = data.treeInstances.OrderBy(t =>
                {
                    var p = origin + Vector3.Scale(t.position, data.size);
                    return new Vector2(p.x - root.x, p.z - root.z).sqrMagnitude;
                }).First();
                var prototype = data.treePrototypes[painted.prototypeIndex].prefab;
                if (!prototype.name.Equals("Pine_B")) throw new InvalidOperationException("Unexpected native hero " + prototype.name);
                solo = UnityEngine.Object.Instantiate(prototype, root, Quaternion.Euler(0f, painted.rotation * Mathf.Rad2Deg, 0f));
                solo.transform.localScale = Vector3.Scale(solo.transform.localScale,
                    new Vector3(painted.widthScale, painted.heightScale, painted.widthScale));
                var lod = solo.GetComponent<LODGroup>();
                lod.ForceLOD(0);
                View("hero-under-pine-b-lod0", eye, canopy, 82f);
                yield return null;
                lod.ForceLOD(2);
                View("hero-under-pine-b-lod2", eye, canopy, 82f);
                yield return null;
            }
            finally
            {
                if (solo != null) UnityEngine.Object.DestroyImmediate(solo);
                for (int i = 0; i < terrains.Length; i++) terrains[i].drawTreesAndFoliage = foliage[i];
            }
        }

        sealed class NativePlacementAudit
        {
            internal byte[] bytes;
            internal Vector3[] points;
            internal Placement[] placements;
            internal float[] proposedY;
            internal readonly List<string> currentFailures = new List<string>();
            internal readonly List<string> proposedFailures = new List<string>();
            internal string summary;

            internal void RequireCurrentValid()
            {
                if (currentFailures.Count != 0)
                    throw new InvalidOperationException("Native placement gate failed after full inventory: " +
                        currentFailures.Count + " placements. " + string.Join("; ", currentFailures.Take(8)));
            }
        }

        // Read-only: inventory every record before reporting a failing gate.
        // No first-invalid-row early exit can hide the other placements.
        public static void AuditPlacementGrounding() => RunPlacementGrounding(false);

        // Explicit asset mutation entry point. Never called by photo/QA runs.
        // It changes only each existing record's Y float, not X/Z, density,
        // yaw, width, heightScale, count, mesh, material or scene serialization.
        public static void BakePlacementGrounding() => RunPlacementGrounding(true);

        static void RunPlacementGrounding(bool bake)
        {
            int exitCode = 0;
            try
            {
                Open();
                NativePlacementAudit before = InspectNativePlacements("native-grounding-before");
                if (bake) BakeGrounding(before);
                else before.RequireCurrentValid();
            }
            catch (Exception error)
            {
                exitCode = 2;
                Debug.LogException(error);
            }
            finally
            {
                try { CleanupProbe(); }
                finally { if (Application.isBatchMode) EditorApplication.Exit(exitCode); }
            }
        }

        static Vector3[] ReadPlacements()
        {
            NativePlacementAudit audit = InspectNativePlacements("native-placement-measurements");
            audit.RequireCurrentValid();
            measuredPlacements = audit.placements;
            return audit.points;
        }

        static NativePlacementAudit InspectNativePlacements(string reportName, byte[] sourceBytes = null)
        {
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(PlacementPath);
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(TacticalMesh);
            if (asset == null || mesh == null) throw new InvalidOperationException("Missing tactical placement or mesh asset");
            byte[] bytes = sourceBytes ?? asset.bytes;
            using var input = new BinaryReader(new MemoryStream(bytes, false));
            if (bytes.Length < 8 || input.ReadInt32() != 0x31304241)
                throw new InvalidOperationException("Wrong placement format");
            int count = input.ReadInt32();
            if (count <= 0 || count > 4096 || bytes.Length != 8 + count * 24)
                throw new InvalidOperationException("Placement count/length mismatch");
            var audit = new NativePlacementAudit
            {
                bytes = bytes, points = new Vector3[count], placements = new Placement[count], proposedY = new float[count]
            };
            Bounds bounds = mesh.bounds;
            if (!float.IsFinite(bounds.max.y) || bounds.max.y <= 0f)
                throw new InvalidOperationException("Tactical mesh has invalid height bounds");
            var rows = new List<string>
            {
                "index,x,y,z,width,height_scale,yaw,native_ground,slope_degrees,root_sink,top_above_ground,mesh_bottom_above_ground,proposed_y,proposed_top_above_ground,grounding_delta,collider_count,proposed_collider_count,colliders,proposed_colliders,violations,proposed_violations"
            };
            float minSink = float.PositiveInfinity, maxSink = float.NegativeInfinity;
            float minTop = float.PositiveInfinity, maxTop = float.NegativeInfinity;
            float minProposedTop = float.PositiveInfinity, maxProposedTop = float.NegativeInfinity;
            float maxSlope = 0f, maxCorrection = 0f;
            int sampled = 0, currentOverlaps = 0, proposedOverlaps = 0;
            Physics.SyncTransforms();
            for (int i = 0; i < count; i++)
            {
                var point = new Vector3(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                float width = input.ReadSingle(), heightScale = input.ReadSingle(), yaw = input.ReadSingle();
                audit.points[i] = point;
                var current = new List<string>();
                var proposed = new List<string>();
                float ground = float.NaN, slope = float.NaN, sink = float.NaN, top = float.NaN;
                float bottom = float.NaN, newY = float.NaN, proposedTop = float.NaN, delta = float.NaN;
                string[] collisions = Array.Empty<string>(), newCollisions = Array.Empty<string>();
                if (!float.IsFinite(point.x) || !float.IsFinite(point.y) || !float.IsFinite(point.z) ||
                    !float.IsFinite(width) || !float.IsFinite(heightScale) || !float.IsFinite(yaw))
                {
                    current.Add("non-finite-record");
                    proposed.Add("non-finite-record");
                }
                else
                {
                    try
                    {
                        Terrain tile = TerrainAt(point);
                        ground = Height(tile, point);
                        slope = Slope(tile, point);
                        if (!float.IsFinite(ground) || !float.IsFinite(slope))
                            throw new InvalidOperationException("Non-finite native terrain sample");
                        top = point.y + heightScale * bounds.max.y - ground;
                        bottom = point.y + heightScale * bounds.min.y - ground;
                        sink = ground - point.y;
                        newY = ground - GroundingSink;
                        proposedTop = newY + heightScale * bounds.max.y - ground;
                        delta = newY - point.y;
                        audit.proposedY[i] = newY;
                        var oldPlacement = new Placement(point, width, heightScale, yaw, bounds);
                        var newPlacement = new Placement(new Vector3(point.x, newY, point.z), width, heightScale, yaw, bounds);
                        audit.placements[i] = oldPlacement;
                        collisions = PlacementColliders(oldPlacement);
                        newCollisions = PlacementColliders(newPlacement);
                        if (top < 1.197f || top > 1.303f) current.Add("height-outside-1.2-1.3m");
                        if (sink < .018f || sink > .047f) current.Add("root-sink-outside-18-47mm");
                        if (proposedTop < 1.2f || proposedTop > 1.3f) proposed.Add("projected-height-outside-1.2-1.3m");
                        if (Mathf.Abs(delta) > MaximumGroundingCorrection) proposed.Add("correction-exceeds-250mm-guard");
                        if (width < 2.5f || width > 2.77f || heightScale <= 0f || yaw < 0f || yaw >= 360f)
                        {
                            current.Add("invalid-size-or-yaw"); proposed.Add("invalid-size-or-yaw");
                        }
                        if (ground <= -36f) { current.Add("water-clearance"); proposed.Add("water-clearance"); }
                        if (collisions.Length != 0) { current.Add("saved-collider-overlap"); currentOverlaps++; }
                        if (newCollisions.Length != 0) { proposed.Add("projected-saved-collider-overlap"); proposedOverlaps++; }
                        sampled++;
                        minSink = Mathf.Min(minSink, sink); maxSink = Mathf.Max(maxSink, sink);
                        minTop = Mathf.Min(minTop, top); maxTop = Mathf.Max(maxTop, top);
                        minProposedTop = Mathf.Min(minProposedTop, proposedTop); maxProposedTop = Mathf.Max(maxProposedTop, proposedTop);
                        maxSlope = Mathf.Max(maxSlope, slope); maxCorrection = Mathf.Max(maxCorrection, Mathf.Abs(delta));
                    }
                    catch (Exception error)
                    {
                        string reason = "native-sample-error:" + error.GetType().Name + ":" + error.Message;
                        current.Add(reason); proposed.Add(reason);
                    }
                }
                if (current.Count != 0) audit.currentFailures.Add(i + ":" + string.Join("|", current));
                if (proposed.Count != 0) audit.proposedFailures.Add(i + ":" + string.Join("|", proposed));
                rows.Add(FormattableString.Invariant(
                    $"{i},{point.x:R},{point.y:R},{point.z:R},{width:R},{heightScale:R},{yaw:R},{ground:R},{slope:R},{sink:R},{top:R},{bottom:R},{newY:R},{proposedTop:R},{delta:R},{collisions.Length},{newCollisions.Length},{Csv(string.Join("|", collisions))},{Csv(string.Join("|", newCollisions))},{Csv(string.Join("|", current))},{Csv(string.Join("|", proposed))}"));
            }
            audit.summary = FormattableString.Invariant(
                $"records={count} sampled={sampled} failing={audit.currentFailures.Count} proposedFailing={audit.proposedFailures.Count} sinkMin={minSink:R} sinkMax={maxSink:R} topMin={minTop:R} topMax={maxTop:R} proposedTopMin={minProposedTop:R} proposedTopMax={maxProposedTop:R} maxSlope={maxSlope:R} maxAbsYCorrection={maxCorrection:R} colliderOverlapSites={currentOverlaps} proposedColliderOverlapSites={proposedOverlaps}");
            File.WriteAllLines(Path.Combine(output, reportName + ".csv"), rows);
            File.WriteAllLines(Path.Combine(output, reportName + "-summary.txt"), new[]
            {
                "sourceSha256=" + Sha256(bytes), "meshBoundsMin=" + bounds.min.ToString("R"),
                "meshBoundsMax=" + bounds.max.ToString("R"), "nativeHeight=Terrain.SampleHeight+Terrain.GetPosition.y",
                "groundingTargetSink=" + GroundingSink.ToString("R", CultureInfo.InvariantCulture), audit.summary,
                "currentFailures=" + string.Join(";", audit.currentFailures),
                "proposedFailures=" + string.Join(";", audit.proposedFailures)
            });
            Debug.Log("AARIS_BUSH_NATIVE_GROUNDING " + reportName + " " + audit.summary);
            return audit;
        }

        static string[] PlacementColliders(Placement placement) =>
            Physics.OverlapBox(placement.centre, placement.halfSize, placement.rotation,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                .Where(collider => !(collider is TerrainCollider))
                .Select(collider => collider.gameObject.scene.name + "/" + collider.name)
                .Distinct().OrderBy(name => name, StringComparer.Ordinal).ToArray();

        static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

        static string Sha256(byte[] value)
        {
            using SHA256 hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(value)).Replace("-", "").ToLowerInvariant();
        }

        static void BakeGrounding(NativePlacementAudit before)
        {
            if (before.points.Length != 328)
                throw new InvalidOperationException("Grounding bake is guarded to the reviewed 328 existing placements");
            if (before.proposedFailures.Count != 0)
                throw new InvalidOperationException("Grounding-only correction is not safe: " +
                    before.proposedFailures.Count + " projected failures; inspect the complete CSV before changing anything");
            byte[] patched = (byte[])before.bytes.Clone();
            using (var stream = new MemoryStream(patched, true))
            using (var writer = new BinaryWriter(stream))
                for (int i = 0; i < before.points.Length; i++)
                {
                    stream.Position = 8 + i * 24 + 4;
                    writer.Write(before.proposedY[i]);
                }
            for (int i = 0; i < patched.Length; i++)
                if ((i < 8 || (i - 8) % 24 < 4 || (i - 8) % 24 >= 8) && patched[i] != before.bytes[i])
                    throw new InvalidOperationException("Grounding bake attempted to change a non-Y byte");
            NativePlacementAudit preview = InspectNativePlacements("native-grounding-proposed", patched);
            preview.RequireCurrentValid();
            string file = Path.GetFullPath(Path.Combine(Application.dataPath, "..", PlacementPath));
            if (!File.ReadAllBytes(file).SequenceEqual(before.bytes))
                throw new InvalidOperationException("Placement asset changed since native preflight; refusing to overwrite it");
            File.WriteAllBytes(Path.Combine(output, "placement-grounding-before.bytes"), before.bytes);
            File.WriteAllBytes(Path.Combine(output, "placement-grounding-proposed.bytes"), patched);
            bool changed = !patched.SequenceEqual(before.bytes);
            try
            {
                if (changed)
                {
                    File.WriteAllBytes(file, patched);
                    AssetDatabase.ImportAsset(PlacementPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                }
                NativePlacementAudit after = InspectNativePlacements("native-grounding-after");
                if (!after.bytes.SequenceEqual(patched))
                    throw new InvalidOperationException("Imported placement bytes differ from the preflighted buffer");
                after.RequireCurrentValid();
                File.WriteAllLines(Path.Combine(output, "native-grounding-bake-result.txt"), new[]
                {
                    "asset=" + PlacementPath, "changed=" + changed,
                    "beforeSha256=" + Sha256(before.bytes), "afterSha256=" + Sha256(after.bytes),
                    "changedFields=Y only; X/Z,width,heightScale,yaw,count and all other bytes preserved",
                    "before " + before.summary, "after " + after.summary
                });
                Debug.Log("AARIS_BUSH_GROUNDING_BAKE_PASS changed=" + changed + " sha256=" + Sha256(after.bytes));
            }
            catch
            {
                if (changed)
                {
                    File.WriteAllBytes(file, before.bytes);
                    AssetDatabase.ImportAsset(PlacementPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                    Debug.LogError("AARIS_BUSH_GROUNDING_BAKE_ROLLED_BACK");
                }
                throw;
            }
        }

        static Vector3 InspectPlacement(Vector3[] sites)
        {
            Physics.SyncTransforms();
            var reserved = new List<Vector3>();
            foreach (var site in measuredPlacements)
            {
                if (Physics.OverlapBox(site.centre, site.halfSize, site.rotation,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                    .Any(collider => !(collider is TerrainCollider)))
                    reserved.Add(site.point);
            }
            Debug.Log("AARIS_BUSH_SAVED_COLLIDER_OVERLAPS=" + reserved.Count);
            foreach (var blocked in reserved) Debug.Log("AARIS_BUSH_OVERLAP " + blocked.ToString("F3"));
            if (reserved.Count != 0)
                throw new InvalidOperationException("Tactical placements overlap saved non-terrain colliders");
            var focus = new Vector3(418f, 0f, -350f);
            var best = sites.Select(p => new { pos = p, slope = Slope(TerrainAt(p), p) })
                .Where(c => c.slope < 6f && c.pos.y > -29f)
                .Where(c => sites.Count(p => (p - c.pos).sqrMagnitude < 5f * 5f) == 1)
                .OrderBy(c => Vector2.Distance(new Vector2(c.pos.x, c.pos.z), new Vector2(focus.x, focus.z)))
                .First();
            Debug.Log(FormattableString.Invariant($"AARIS_BUSH_HERO_SITE {best.pos.x:F5},{best.pos.y:F5},{best.pos.z:F5} slope={best.slope:F2}"));
            return best.pos;
        }

        static IEnumerable<object> CandidateBushFrames(AarisTacticalBushScatter scatter, Vector3 point, bool masksOnly = false)
        {
            if (scatter == null || !scatter.isActiveAndEnabled)
                throw new InvalidOperationException("Saved tactical bush scene binding is missing");
            string masksOnlySetting = Environment.GetEnvironmentVariable("AARIS_BUSH_MASKS_ONLY");
            if (!string.IsNullOrEmpty(masksOnlySetting) && masksOnlySetting != "0" && masksOnlySetting != "1")
                throw new InvalidOperationException("AARIS_BUSH_MASKS_ONLY must be 0 or 1");
            bool skipContextFrames = masksOnlySetting == "1";
            float actorOffsetX = ProbeOffset("AARIS_BUSH_ACTOR_OFFSET_X");
            float actorOffsetZ = ProbeOffset("AARIS_BUSH_ACTOR_OFFSET_Z");
            string interactionSetting = Environment.GetEnvironmentVariable("AARIS_BUSH_PLAYER_INTERACTION");
            if (!string.IsNullOrEmpty(interactionSetting) && interactionSetting != "0" && interactionSetting != "1")
                throw new InvalidOperationException("Player interaction mode must be 0 or 1");
            bool playerInteraction = interactionSetting != "0";
            // The chosen bush's original matrix never moves. Offset only the
            // crouched actor and its production 1.25 m contact field/camera aim.
            Vector3 root = point + new Vector3(actorOffsetX, 0f, actorOffsetZ);
            root.y = Height(TerrainAt(root), root);
            Vector4 actorInteractor = playerInteraction
                ? new Vector4(root.x, root.y, root.z, 1f / (1.25f * 1.25f)) : Vector4.zero;
            var body = BakeCrouchPose(MakeActor(root), root);
            GameObject actor = body.gameObject;
            Material[] originalMaterials = body.sharedMaterials;
            var terrains = Terrain.activeTerrains;
            bool[] heightmaps = terrains.Select(t => t.drawHeightmap).ToArray();
            bool[] vegetation = terrains.Select(t => t.drawTreesAndFoliage).ToArray();
            var background = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None)
                .Where(r => r != body && r.enabled && !r.forceRenderingOff).ToArray();
            bool savedScatter = scatter.enabled;
            CameraClearFlags savedClear = camera.clearFlags;
            Color savedBackground = camera.backgroundColor;
            bool savedHdr = camera.allowHDR;
            int savedMask = camera.cullingMask;
            Vector4 savedInteractor = Shader.GetGlobalVector("_AarisGrassInteractor");
            var bushField = typeof(AarisTacticalBushScatter).GetField("bushes", BindingFlags.Instance | BindingFlags.NonPublic);
            var materialField = typeof(AarisTacticalBushScatter).GetField("material", BindingFlags.Instance | BindingFlags.NonPublic);
            if (bushField == null || materialField == null)
                throw new InvalidOperationException("Production submission inspection fields changed");
            Array allBushes = bushField.GetValue(scatter) as Array;
            if (allBushes == null || allBushes.Length != measuredPlacements.Length)
                throw new InvalidOperationException("Production scatter did not load every authored placement");
            Type bushType = allBushes.GetType().GetElementType();
            FieldInfo matrixField = bushType.GetField("matrix", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (matrixField == null) throw new InvalidOperationException("Production bush matrix unavailable");
            Array oneBush = Array.CreateInstance(bushType, 1);
            int selectedCount = 0;
            foreach (object bush in allBushes)
            {
                Matrix4x4 matrix = (Matrix4x4)matrixField.GetValue(bush);
                if ((matrix.MultiplyPoint3x4(Vector3.zero) - point).sqrMagnitude < .000001f)
                {
                    oneBush.SetValue(bush, 0);
                    selectedCount++;
                }
            }
            if (selectedCount != 1) throw new InvalidOperationException("Selected authored bush is not unique");
            Material savedMaterial = materialField.GetValue(scatter) as Material;
            Material diagnosticMaterial = null;
            var mask = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave };
            mask.SetColor("_BaseColor", Color.magenta);
            mask.SetTexture("_BaseMap", Texture2D.whiteTexture);
            mask.SetFloat("_Cull", 0f);
            var result = new List<string> {
                "distance,angle,width,height,fov,clear_px,visible_px,visible_fraction,one_pixel_fraction,sample_quality,foliage_crop_px,player_interaction,actor_offset_x,actor_offset_z"
            };
            var metadata = new List<string> {
                "Unity=" + Application.unityVersion,
                "GraphicsDevice=" + SystemInfo.graphicsDeviceName,
                "GraphicsApi=" + SystemInfo.graphicsDeviceType,
                "MaskSource=one exact saved bush; unchanged production RenderMeshInstanced callback",
                "ActorSource=complete imported crouch pose; static baked mesh; not distant rival LOD",
                "Resolution=" + CoverageWidth + "x" + CoverageHeight,
                "ScopeFov=15",
                "CloseFov=65",
                "ContextFramesSkipped=" + skipContextFrames,
                "CoverageQuantization=one_pixel_fraction; fewer than 25 actor pixels is coarse evidence",
                "Placement=" + point.ToString("F5"),
                "ActorGroundPosition=" + root.ToString("F5"),
                "PlayerInteraction=" + playerInteraction,
                "InteractorInverseRadiusSquared=" + actorInteractor.w.ToString("R", CultureInfo.InvariantCulture),
                "ActorOffsetX=" + actorOffsetX.ToString("R", CultureInfo.InvariantCulture),
                "ActorOffsetZ=" + actorOffsetZ.ToString("R", CultureInfo.InvariantCulture)
            };
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline)
            {
                metadata.Add("RenderScale=" + pipeline.renderScale.ToString("R", CultureInfo.InvariantCulture));
                metadata.Add("PipelineMSAA=" + pipeline.msaaSampleCount);
                metadata.Add("ShadowDistance=" + pipeline.shadowDistance.ToString("R", CultureInfo.InvariantCulture));
            }
            try
            {
                // Optional diagnostic overrides never edit the source material and
                // are recorded. A cutoff trial does not certify its mip coverage.
                string cutoffText = Environment.GetEnvironmentVariable("AARIS_BUSH_ALPHA_CUTOFF");
                string fadeStartText = Environment.GetEnvironmentVariable("AARIS_BUSH_FADE_START");
                string fadeEndText = Environment.GetEnvironmentVariable("AARIS_BUSH_FADE_END");
                if (!string.IsNullOrEmpty(cutoffText) || !string.IsNullOrEmpty(fadeStartText) || !string.IsNullOrEmpty(fadeEndText))
                {
                    diagnosticMaterial = new Material(savedMaterial) { name = "Temporary tactical coverage trial", hideFlags = HideFlags.HideAndDontSave };
                    Override("Vector1_a5b8b09028ce49a39f4d090894c89e22", cutoffText, .1f, .9f);
                    Override("Distance_Fade_Start", fadeStartText, 0f, 32768f);
                    Override("Distance_Fade_End", fadeEndText, 1f, 32768f);
                    if (diagnosticMaterial.GetFloat("Distance_Fade_End") <= diagnosticMaterial.GetFloat("Distance_Fade_Start"))
                        throw new InvalidOperationException("Invalid diagnostic fade interval");
                    materialField.SetValue(scatter, diagnosticMaterial);
                }
                foreach (Renderer renderer in background) renderer.forceRenderingOff = true;
                foreach (Terrain terrain in terrains)
                {
                    terrain.drawHeightmap = false;
                    terrain.drawTreesAndFoliage = false;
                }
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.allowHDR = false;
                Shader.SetGlobalVector("_AarisGrassInteractor", actorInteractor);
                body.sharedMaterials = Enumerable.Repeat(mask, originalMaterials.Length).ToArray();
                yield return null;
                for (int angle = 0; angle < 360; angle += 45)
                    foreach (object step in Measure(6f, angle, 65f, "mask-close-" + angle.ToString(CultureInfo.InvariantCulture)))
                        yield return step;
                if (Environment.GetEnvironmentVariable("AARIS_BUSH_CLOSE_ONLY") != "1")
                {
                    foreach (int metres in new[] { 75, 80, 85, 95, 240, 360, 480, 599 })
                        foreach (object step in Measure(metres, 135, 15f, metres == 480 ? "bush-scope-480" : null))
                            yield return step;
                    foreach (int angle in new[] { 0, 90, 270 })
                        foreach (object step in Measure(480f, angle, 15f, "bush-scope-480-" + angle))
                            yield return step;
                }
                File.WriteAllLines(Path.Combine(output, "bush-coverage.csv"), result);
                File.WriteAllLines(Path.Combine(output, "bush-coverage-context.txt"), metadata);
                if (skipContextFrames)
                {
                    Debug.Log("AARIS_BUSH_NATIVE_MEASUREMENTS_COMPLETE mode=coverage-masks-only contextFramesSkipped=true; outside/inside visual acceptance requires separate photographs");
                    // Iterator disposal executes the normal finally restoration.
                    // This explicit mode never changes MSAA, resolution, native
                    // foliage shaders, saved placements or production materials.
                    yield break;
                }
                RestoreLandscape();
                body.sharedMaterials = originalMaterials;
                var front = root + Direction(135) * 5.2f + Vector3.up * 1.44f;
                scatter.enabled = false;
                yield return null;
                View("bush-clear-crouch", front, root + Vector3.up * .67f, 65f);
                yield return null;
                scatter.enabled = true;
                yield return null;
                View("bush-outside-crouch", front, root + Vector3.up * .67f, 65f);
                yield return null;
                View("bush-side-crouch", root + Direction(45) * 5.2f + Vector3.up * 1.44f,
                    root + Vector3.up * .67f, 65f);
                yield return null;
                actor.SetActive(false);
                if (!masksOnly)
                {
                    var inside = root;
                    var forward = Direction(135);
                    var shoulder = Vector3.Cross(Vector3.up, forward);
                    Shader.SetGlobalVector("_AarisGrassInteractor", actorInteractor);
                    View("bush-inside-crouch", inside + Vector3.up * .94f,
                        inside + forward * 6f + Vector3.up * .94f, 65f);
                    yield return null;
                    View("bush-crouch-hip-camera", inside + Vector3.up * .94f + shoulder * .30f - forward * 4.2f,
                        inside + Vector3.up * .94f + forward * 6f, 65f);
                    yield return null;
                    View("bush-crouch-ads-camera", inside + Vector3.up * .94f + shoulder * .60f - forward * 2.2f,
                        inside + Vector3.up * .94f + forward * 6f, 35f);
                    yield return null;
                    Shader.SetGlobalVector("_AarisGrassInteractor", savedInteractor);
                    View("bush-field", root + new Vector3(-18f, 7f, -22f), root, 56f);
                    yield return null;
                }
                Debug.Log("AARIS_BUSH_NATIVE_MEASUREMENTS_COMPLETE; visual/density acceptance requires review");
            }
            finally
            {
                RestoreLandscape();
                Shader.SetGlobalVector("_AarisGrassInteractor", savedInteractor);
                materialField.SetValue(scatter, savedMaterial);
                scatter.enabled = false;
                scatter.enabled = savedScatter;
                if (diagnosticMaterial != null) UnityEngine.Object.DestroyImmediate(diagnosticMaterial);
                UnityEngine.Object.DestroyImmediate(mask);
                Mesh bakedMesh = body != null ? body.GetComponent<MeshFilter>().sharedMesh : null;
                if (actor != null) UnityEngine.Object.DestroyImmediate(actor);
                if (bakedMesh != null) UnityEngine.Object.DestroyImmediate(bakedMesh);
            }

            void Override(string property, string text, float low, float high)
            {
                if (string.IsNullOrEmpty(text)) return;
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                    !float.IsFinite(value) || value < low || value > high)
                    throw new InvalidOperationException("Invalid diagnostic material override " + property);
                diagnosticMaterial.SetFloat(property, value);
                metadata.Add("DIAGNOSTIC_OVERRIDE " + property + "=" + value.ToString("R", CultureInfo.InvariantCulture));
            }

            void RestoreLandscape()
            {
                camera.cullingMask = savedMask;
                camera.clearFlags = savedClear;
                camera.backgroundColor = savedBackground;
                camera.allowHDR = savedHdr;
                for (int i = 0; i < terrains.Length; i++)
                {
                    terrains[i].drawHeightmap = heightmaps[i];
                    terrains[i].drawTreesAndFoliage = vegetation[i];
                }
                foreach (Renderer renderer in background)
                    if (renderer != null) renderer.forceRenderingOff = false;
            }

            IEnumerable<object> Measure(float metres, int angle, float fov, string file)
            {
                Position(root + Direction(angle) * metres + Vector3.up * 1.44f, root + Vector3.up * .63f, fov);
                scatter.enabled = false;
                yield return null;
                Color32[] clear = Render(CoverageWidth, CoverageHeight, file == null ? null : file + "-clear");
                yield return null;
                scatter.enabled = true;
                // Use the exact production matrix/bounds/culling/submission for
                // the selected bush. Other saved bushes cannot contaminate masks.
                bushField.SetValue(scatter, oneBush);
                yield return null;
                Color32[] covered = Render(CoverageWidth, CoverageHeight, file);
                yield return null;
                int total = 0, visible = 0, foliage = 0;
                int cropHalfWidth = metres > 6f ? CoverageWidth / 32 : CoverageWidth / 4;
                int cropHalfHeight = metres > 6f ? CoverageHeight / 20 : CoverageHeight / 3;
                for (int i = 0; i < clear.Length; i++)
                {
                    Color32 color = covered[i];
                    if (color.g > 24 && color.g > color.r && color.g > color.b &&
                        Mathf.Abs(i % CoverageWidth - CoverageWidth / 2) < cropHalfWidth &&
                        Mathf.Abs(i / CoverageWidth - CoverageHeight / 2) < cropHalfHeight) foliage++;
                    if (!IsActor(clear[i])) continue;
                    total++;
                    if (IsActor(color)) visible++;
                }
                if (metres <= 6f && total < 1000)
                    throw new InvalidOperationException("Native close crouched silhouette has insufficient pixels");
                string quality = total < 4 ? "insufficient" : total < 25 ? "coarse" : "resolved";
                result.Add(FormattableString.Invariant(
                    $"{metres:F0},{angle},{CoverageWidth},{CoverageHeight},{fov:F1},{total},{visible},{(total == 0 ? -1f : (float)visible / total):F4},{(total == 0 ? -1f : 1f / total):F4},{quality},{foliage},{(playerInteraction ? 1 : 0)},{actorOffsetX:F3},{actorOffsetZ:F3}"));
                Debug.Log("AARIS_BUSH_COVERAGE " + result[result.Count - 1]);
            }
        }

        static float ProbeOffset(string name)
        {
            string text = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(text)) return 0f;
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                !float.IsFinite(value) || Mathf.Abs(value) > 1f)
                throw new InvalidOperationException("Invalid diagnostic actor offset " + name);
            return value;
        }

        static MeshRenderer BakeCrouchPose(GameObject imported, Vector3 root)
        {
            var sourceMeshes = new List<Mesh>();
            var combines = new List<CombineInstance>();
            var materials = new List<Material>();
            foreach (var skin in imported.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (skin.sharedMesh == null || skin.sharedMesh.vertexCount == 0) continue;
                var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                skin.BakeMesh(mesh);
                sourceMeshes.Add(mesh);
                var matrix = skin.transform.localToWorldMatrix;
                var skinMaterials = skin.sharedMaterials;
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    if (i >= skinMaterials.Length || skinMaterials[i] == null)
                        throw new InvalidOperationException("Imported crouch renderer has a missing material slot");
                    combines.Add(new CombineInstance { mesh = mesh, subMeshIndex = i, transform = matrix });
                    materials.Add(skinMaterials[i]);
                }
            }
            if (combines.Count == 0) throw new InvalidOperationException("Imported crouch pose has no skin geometry");
            var baked = new Mesh { name = "Complete TacticalSoldier crouch mesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
            baked.CombineMeshes(combines.ToArray(), false, true);
            ReleaseActorGraphs();
            foreach (var mesh in sourceMeshes) UnityEngine.Object.DestroyImmediate(mesh);
            var positions = baked.vertices;
            var bounds = new Bounds(positions[0], Vector3.zero);
            foreach (var position in positions) bounds.Encapsulate(position);
            if (bounds.size.y < .75f || bounds.size.y > 1.45f || bounds.size.x > 2f || bounds.size.z > 2f)
                throw new InvalidOperationException("Baked crouch mesh has unexpected dimensions " + bounds.size.ToString("F3"));
            var floor = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            for (int i = 0; i < positions.Length; i++) positions[i] -= floor;
            baked.vertices = positions;
            baked.RecalculateBounds();
            var geometry = new GameObject("Temporary native crouch silhouette") { hideFlags = HideFlags.HideAndDontSave };
            geometry.transform.position = root + Vector3.up * .008f;
            geometry.AddComponent<MeshFilter>().sharedMesh = baked;
            var renderer = geometry.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials.ToArray();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            UnityEngine.Object.DestroyImmediate(imported);
            Debug.Log($"AARIS_BUSH_BAKED_ACTOR vertices={baked.vertexCount} bounds={baked.bounds.size.ToString("F3")} centre={renderer.bounds.center.ToString("F3")}");
            return renderer;
        }

        static void TerrainGrassVariants()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(TacticalMaterial);
            if (material == null || !material.enableInstancing || !material.shader.isSupported ||
                material.GetFloat("Distance_Fade_End") <= 480f ||
                material.GetFloat("Distance_Fade_End") <= material.GetFloat("Distance_Fade_Start"))
                throw new InvalidOperationException("Tactical cover material lost its instancing or distance settings");
            AarisTerrainGrassVariantQA.VerifyCurrentProcess();

        }
    }
}

#endif
