// Copy into Assets/AarisWorld/Editor in a disposable hydrated project.
// Run with -batchmode -force-glcore -executeMethod AarisDistantGrassQA.Run
// and a fresh directory in AARIS_RENDER_PROBE_OUT.
#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using Aaris.MapReview;
using Aaris.MapReview.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class AarisDistantGrassQA
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int Width = 512, Height = 288;
    private static readonly int[] Stops = { 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80 };

    public static void Run()
    {
        if (!Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            throw new InvalidOperationException("Use a graphical batch Editor");
        EditorSceneManager.OpenScene(AarisMatchLoading.WorldScenePath);
        EditorApplication.delayCall += Inspect;
    }

    private static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidDataException(reason);
    }

    private static void Call(AarisDistantGrass target, string method) =>
        typeof(AarisDistantGrass).GetMethod(method, Hidden).Invoke(target, null);

    private static AarisDistantGrass.Tile[] Layers(AarisDistantGrass target) =>
        (AarisDistantGrass.Tile[])typeof(AarisDistantGrass).GetField("tiles", Hidden).GetValue(target);

    // The same instance transform selects a silhouette in both GPU passes.
    // Check the actual stream, including slots that were occupied by a
    // different kind of plant before the camera crossed a patch boundary.
    private delegate bool PlaneTest(in Matrix4x4 matrix, in Plane plane);

    private delegate int SelectPlanes(Bounds bounds, float radius, out int other);

    private static void CheckPatchPlanes(AarisDistantGrass layer)
    {
        var select = (SelectPlanes)typeof(AarisDistantGrass).GetMethod("CuttingPlane", Hidden)
            .CreateDelegate(typeof(SelectPlanes), layer);
        var planes = (Plane[])typeof(AarisDistantGrass).GetField("planes", Hidden).GetValue(layer);
        // A shallow patch with roots spanning +/-8 m horizontally and +/-.5 m vertically.
        // The silhouette bounds include a further 2 m around every side.
        var patch = new Bounds(Vector3.zero, new Vector3(20f, 5f, 20f));
        planes[0] = new Plane(Vector3.up, 1f);
        planes[1] = new Plane(Vector3.right, 6f);
        planes[2] = new Plane(Vector3.down, 25f);
        planes[3] = new Plane(Vector3.left, 25f);
        Check(select(patch, 2f, out int other) == 1 && other == -1,
            "Discarded the farther plane that still cuts the roots");
        planes[1] = new Plane(Vector3.right, 9f);
        Check(select(patch, 2f, out other) == -1 && other == -1,
            "Interior roots still need per-plant plane checks");
        planes[0] = new Plane(Vector3.up, .5f);
        planes[1] = new Plane(new Vector3(1, 0, 1).normalized, 10f);
        Check(select(patch, 2f, out other) == 0 && other == 1,
            "Lost a grazing or diagonal plane");
    }

    private static void CheckResidentBounds(AarisDistantGrass layer, Matrix4x4[] matrices)
    {
        var mesh = (Mesh)typeof(AarisDistantGrass).GetField("tuft", Hidden).GetValue(layer);
        Check(mesh.vertexCount == 48, "Unexpected distant vertex budget");
        var slots = (Array)typeof(AarisDistantGrass).GetField("slots", Hidden).GetValue(layer);
        var type = slots.GetType().GetElementType();
        var outside = (PlaneTest)typeof(AarisDistantGrass)
            .GetMethod("OutsidePlane", BindingFlags.Static | BindingFlags.NonPublic)
            .CreateDelegate(typeof(PlaneTest));
        int slot = 0, tested = 0;
        foreach (var cell in slots)
        {
            int count = (int)type.GetField("count").GetValue(cell);
            float radius = (float)type.GetField("radius").GetValue(cell);
            var bounds = (Bounds)type.GetField("bounds").GetValue(cell);
            for (int i = 0; i < count; i++)
            {
                Matrix4x4 m = matrices[slot * 64 + i];
                float widthSq = m.m00 * m.m00 + m.m02 * m.m02;
                float envelope = Mathf.Sqrt(.55f * .55f * widthSq + m.m11 * m.m11);
                Check(m.m00 == m.m22 && m.m02 == -m.m20 && widthSq > 0f && m.m11 > 0f,
                    "Degenerate or stale silhouette rotation");
                Check(envelope <= radius && bounds.Contains(new Vector3(m.m03, m.m13, m.m23)),
                    "Foreground silhouette can cross the rejection plane");
                // Rotate the plane through each real plant's enclosing sphere.
                // Even a grazing tip must survive. Beyond the guard the
                // neighbour's larger radius must no longer keep it alive.
                Vector3 n = Quaternion.Euler(i * 17f, slot * 23f, 0f) * Vector3.forward;
                float offset = -Vector3.Dot(n, new Vector3(m.m03, m.m13, m.m23)) - envelope;
                var touching = new Plane(n, offset);
                var beyond = new Plane(n, offset - .04f);
                Check(!outside(in m, in touching) && outside(in m, in beyond),
                    "Root bound did not preserve grazing coverage");
                ++tested;
            }
            slot++;
        }
        Check(tested > 0, "No real instance bounds tested");
        Debug.Log($"AARIS_GRASS_PLANES roots={tested}");
    }

    // Verify the actual runtime predicate in both normal and scoped views.
    // Float roundoff may keep zero-weight roots, never drop positive ones.
    private static void CheckFadeBoundaries()
    {
        var collapsed = (Func<float, float, float, bool>)typeof(AarisDistantGrass)
            .GetMethod("IsCollapsed", BindingFlags.Static | BindingFlags.NonPublic)
            .CreateDelegate(typeof(Func<float, float, float, bool>));
        int kept = 0, culled = 0;
        var random = new System.Random(610);
        foreach (float outer in new[] { 72f, 191f, 260f })
        foreach (float range in new[] { 32f, 36f, 40f, 53.6f, 64f, 80f })
        {
            float inverse = 1f / (range * range);
            Vector3 eye = new Vector3(-992.3f, 26.4f, 1003.1f);
            for (int turn = 0; turn < 24; turn++)
                for (int i = 0; i < 192; i++)
                {
                    float d = i < 12 ? range * .5f + (i - 6) * .0025f :
                        i < 24 ? outer + (i - 18) * .0025f : (float)random.NextDouble() * 95f;
                    Vector3 radial = Quaternion.Euler(turn * 13f, i * 17f, 0f) * Vector3.forward;
                    Vector3 root = eye + radial * d;
                    Vector3 diff = root - eye;
                    float d2 = diff.sqrMagnitude;
                    if (collapsed(d2, inverse, outer * outer))
                    {
                        culled++;
                        Check(d2 * inverse < .25f || d2 > outer * outer,
                            "A nonzero shader root was culled");
                    }
                    else
                    {
                        kept++;
                    }
                }
        }
        Check(kept > 2000 && culled > 2000, "Boundary test did not exercise both paths");
        Debug.Log($"AARIS_GRASS_BOUNDARY kept={kept} collapsed={culled}");
    }

    // Compare the actual row clipper against the old exhaustive frustum
    // walk. Use the outermost legal heights and all four terrain seams.
    private static void CheckScopeRows(Camera eye)
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        var prepare = typeof(AarisDistantGrass).GetMethod("PrepareRows", flags);
        var clip = typeof(AarisDistantGrass).GetMethod("ClipRow", flags);
        Array edges = Array.CreateInstance(typeof(AarisDistantGrass).GetNestedType("RowPlane",
            BindingFlags.NonPublic), 4);
        var planes = new Plane[6];
        var random = new System.Random(610);
        int visited = 0, rejected = 0, protectedNear = 0, inView = 0;
        for (int i = 0; i < 512; ++i)
        {
            float step = (i & 1) == 0 ? 12f : 15.625f;
            float height = (i & 2) == 0 ? 80f : 600f;
            Vector3 origin = new Vector3((i & 4) == 0 ? -64 * step : 0, -35f,
                (i & 8) == 0 ? -64 * step : 0);
            int cx = random.Next(-15, 79), cz = random.Next(-15, 79);
            float pitch = (i % 11 == 0) ? 89.9f : random.Next(-70, 71);
            float yaw = (i % 5 == 0) ? (i % 4) * 90f : (float)random.NextDouble() * 360f;
            eye.transform.SetPositionAndRotation(origin + new Vector3(cx * step,
                height * (float)random.NextDouble(), cz * step), Quaternion.Euler(
                pitch, yaw, i % 3 == 0 ? random.Next(-30, 31) : 0));
            eye.fieldOfView = (i & 16) == 0 ? 8.26f : 23.5f;
            eye.aspect = (i & 32) == 0 ? 2.4f : 1.25f;
            GeometryUtility.CalculateFrustumPlanes(eye, planes);
            prepare.Invoke(null, new object[] { planes, edges, origin, step, height });
            int near = Mathf.CeilToInt(72f / step) + 1;
            int radius = Mathf.CeilToInt(260f / step) + 1;
            int x0 = Math.Max(0, cx - radius), x1 = Math.Min(63, cx + radius);
            for (int z = Math.Max(0, cz - radius); z <= Math.Min(63, cz + radius); z++)
            {
                object[] args = { edges, z, cx, cz, near, x0, x1 };
                clip.Invoke(null, args);
                int first = (int)args[5], last = (int)args[6];
                for (int x = x0; x <= x1; x++)
                {
                    ++visited;
                    bool kept = x >= first && x <= last;
                    if (!kept) ++rejected;
                    if (Math.Abs(x - cx) <= near && Math.Abs(z - cz) <= near)
                    {
                        ++protectedNear;
                        Check(kept, "A turn could evict a nearby patch");
                    }
                    // This box encloses every legal precomputed band, including
                    // the last quantisation bin above the nominal tile height.
                    float span = height * 65536f / 65535f;
                    var bounds = new Bounds(origin + new Vector3((x + .5f) * step,
                        span * .5f, (z + .5f) * step), new Vector3(step + 8f, span + 8f, step + 8f));
                    if (!GeometryUtility.TestPlanesAABB(planes, bounds)) continue;
                    ++inView;
                    Check(kept, "Row rejection lost a potentially visible patch");
                }
            }
        }
        Check(inView > 1000 && protectedNear > 1000 && rejected > visited / 3, "Insufficient row coverage");
        Debug.Log($"AARIS_SCOPE_ROWS visited={visited} rejected={rejected} near={protectedNear} visible={inView}");
    }

    private static Vector3 DensestPatchCentre(AarisDistantGrass.Tile tile)
    {
        int best = 0;
        for (int i = 1; i < tile.offsets.Length - 1; ++i)
            if (tile.offsets[i+1] - tile.offsets[i] > tile.offsets[best+1] - tile.offsets[best])
                best = i;
        return tile.terrain.transform.position + new Vector3(
            best % tile.columns + .5f, 0f, best / tile.columns + .5f) * tile.patchSize;
    }

    // Without height bands the wide view takes the original eager path.
    // Compare identical cold starts, descent, turns and a zoom on landing.
    private static void CheckDescent(AarisDistantGrass layer, Camera eye,
        Action<ScriptableRenderContext, Camera> submit, Action<Camera> setScope)
    {
        var tiles = Layers(layer);
        var bands = Array.ConvertAll(tiles, t => t.heightBands);
        var slots = (Array)typeof(AarisDistantGrass).GetField("slots", Hidden).GetValue(layer);
        const int frames = 120;
        var reference = new Vector4[frames];
        var peak = new int[2];
        var airborne = new int[2];
        int visible = 0, samples = 0;
        try
        {
            foreach (var tile in tiles)
            {
                Vector3 centre = DensestPatchCentre(tile);
                centre.y += tile.terrain.SampleHeight(centre);
                for (int pass = 0; pass < 2; ++pass)
                {
                    Array.Clear(slots, 0, slots.Length);
                    for (int frame = 0; frame < frames; ++frame)
                    {
                        bool zoom = frame == frames - 1;
                        for (int i = 0; i < tiles.Length; ++i)
                            tiles[i].heightBands = pass == 0 && !zoom ? null : bands[i];
                        setScope(zoom ? eye : null);
                        eye.fieldOfView = zoom ? 16.43f : 58f;
                        float range = zoom ? 64f : 40f;
                        Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / (range * range));
                        float height = Mathf.Max(1.7f, 160f - 1.6f * frame);
                        eye.transform.SetPositionAndRotation(
                            centre + new Vector3((frame - 99) * .6f, height, 0f),
                            Quaternion.Euler(zoom ? 4f : 30f, frame * 31f, 0f));
                        submit(default, eye);
                        var counts = new Vector4(layer.SubmittedTufts, layer.SubmittedBatches,
                            layer.CandidateTufts, layer.OutsideViewTufts);
                        if (pass == 0) reference[frame] = counts;
                        else
                        {
                            Check(counts.Equals(reference[frame]), "Descent changed grass coverage");
                            visible += layer.SubmittedTufts;
                            ++samples;
                        }
                        peak[pass] = Math.Max(peak[pass], layer.NearDecodedRoots);
                        if (height > 90f) airborne[pass] += layer.NearDecodedRoots;
                    }
                }
            }
        }
        finally
        {
            for (int i = 0; i < tiles.Length; ++i) tiles[i].heightBands = bands[i];
            setScope(null);
        }
        Debug.Log($"AARIS_GRASS_DESCENT samples={samples} submitted={visible} " +
            $"eagerPeak={peak[0]} pacedPeak={peak[1]} highBefore={airborne[0]} highAfter={airborne[1]}");
        Check(visible > 0 && peak[1] < peak[0] && airborne[1] < airborne[0],
            "Descent did not reduce airborne and peak near-root decoding");
    }

    // Replay the same slow pans with an empty scope cache and with reuse.
    // Include changes of lens and tile. The near cache stays hot in both.
    private static void CheckScopeReuse(AarisDistantGrass layer, Camera eye,
        Action<ScriptableRenderContext, Camera> submit, Action<Camera> setScope, int matrixCount)
    {
        var type = typeof(AarisDistantGrass);
        var near = (Array)type.GetField("slots", Hidden).GetValue(layer);
        var scope = (Array)type.GetField("scopeSlots", Hidden).GetValue(layer);
        Check(near.Length == 13 * 13 && scope.Length == 57 &&
            matrixCount == (near.Length + scope.Length) * 64, "Unexpected island cache budget");
        setScope(eye);
        Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / (64f * 64f));
        const int views = 32;
        var reference = new Vector4[views];
        int decoded = 0, reused = 0, samples = 0;
        long allocated = 0;
        foreach (var tile in Layers(layer))
        {
            Vector3 centre = DensestPatchCentre(tile);
            centre.y += tile.terrain.SampleHeight(centre);
            eye.transform.position = centre + new Vector3(0f, 8f, -140f);
            var aim = Quaternion.LookRotation(centre - eye.transform.position);
            for (int pass = 0; pass < 2; ++pass)
            for (int i = 0; i < views; ++i)
            {
                if (pass == 0 || i == 0) Array.Clear(scope, 0, scope.Length);
                eye.fieldOfView = i < views / 2 ? 16.43f : 8.26f;
                eye.transform.rotation = Quaternion.Euler(0f, (i - 16) * .2f, 0f) * aim;
                long before = GC.GetAllocatedBytesForCurrentThread();
                submit(default, eye);
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                var counts = new Vector4(layer.CandidateTufts, layer.SubmittedTufts,
                    layer.OutsideViewTufts, layer.ScopeDecodedRoots + layer.ScopeReusedRoots);
                if (pass == 0)
                {
                    Check(layer.ScopeReusedRoots == 0, "Unrelated patch matched the cold cache");
                    reference[i] = counts;
                    continue;
                }
                Check(counts.Equals(reference[i]), "Scope reuse changed grass coverage");
                decoded += layer.ScopeDecodedRoots;
                reused += layer.ScopeReusedRoots;
                ++samples;
            }
        }
        Debug.Log($"AARIS_SCOPE_REUSE samples={samples} decoded={decoded} reused={reused} managedBytes={allocated}");
        Check(allocated == 0 && decoded > 0 && reused > 0, "Scope cache ineffective or allocating");
    }

    // Compare freshly baked bands with the legacy 4 m fallback on the same
    // fast turns. Include cache hits so replacement order cannot skew totals.
    private static void CheckScopeMargins(AarisDistantGrass layer, Camera eye,
        Action<ScriptableRenderContext, Camera> submit)
    {
        var tiles = Layers(layer);
        var saved = Array.ConvertAll(tiles, t => t.scopePadding);
        int baseline = 0, bounded = 0, samples = 0;
        foreach (var tile in tiles)
        {
            Vector3 centre = DensestPatchCentre(tile);
            centre.y += tile.terrain.SampleHeight(centre);
            eye.transform.position = centre + new Vector3(0f, 8f, -140f);
            var aim = Quaternion.LookRotation(centre - eye.transform.position);
            foreach (float fov in new[] { 16.43f, 8.26f })
            {
                eye.fieldOfView = fov;
                for (int i = 0; i < 24; ++i)
                {
                    eye.transform.rotation = Quaternion.Euler(0f, i * 47f, 0f) * aim;
                    for (int t = 0; t < tiles.Length; ++t) tiles[t].scopePadding = null;
                    try { submit(default, eye); }
                    finally
                    {
                        for (int t = 0; t < tiles.Length; ++t) tiles[t].scopePadding = saved[t];
                    }
                    int submitted = layer.SubmittedTufts;
                    baseline += layer.ScopeDecodedRoots + layer.ScopeReusedRoots;
                    submit(default, eye);
                    bounded += layer.ScopeDecodedRoots + layer.ScopeReusedRoots;
                    Check(layer.SubmittedTufts == submitted, "Scoped margin changed island coverage");
                    ++samples;
                }
            }
        }
        Debug.Log($"AARIS_SCOPE_MARGINS samples={samples} baseline={baseline} bounded={bounded}");
        Check(bounded > 0 && bounded < baseline, "Scoped margins did not reduce root visits");
    }

    // Exercise the real per-camera callback separately from render/readback.
    // Sample changing views and patch boundaries on every painted island tile.
    private static void CheckMovement(AarisDistantGrass layer)
    {
        var eye = new GameObject("Grass travel").AddComponent<Camera>();
        eye.enabled = false;
        eye.fieldOfView = 58f;
        eye.aspect = 16f / 9f;
        var submit = (Action<ScriptableRenderContext, Camera>)typeof(AarisDistantGrass)
            .GetMethod("Submit", Hidden).CreateDelegate(typeof(Action<ScriptableRenderContext, Camera>), layer);
        Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / 1600f);
        Call(layer, "OnEnable");
        var setScope = (Action<Camera>)typeof(AarisDistantGrass)
            .GetMethod("SetScopeCamera", BindingFlags.Static | BindingFlags.NonPublic)
            .CreateDelegate(typeof(Action<Camera>));
        int samples = 0, scoped = 0, maxScoped = 0;
        long candidates = 0, submitted = 0, batches = 0, splitTufts = 0, outside = 0;
        long allocated = 0, ticks = 0, scopeCandidates = 0, scopeSkipped = 0;
        try
        {
            CheckPatchPlanes(layer);
            CheckScopeRows(eye);
            eye.aspect = 16f / 9f;
            foreach (var tile in Layers(layer))
            {
                Vector3 centre = DensestPatchCentre(tile);
                for (int step = -8; step < 64; step++)
                {
                    Vector3 p = centre + new Vector3((step - 32) * 1.5f, 0, (step - 32) * .5f);
                    p.y += tile.terrain.SampleHeight(p) + 1.7f;
                    eye.transform.SetPositionAndRotation(p, Quaternion.Euler(8f, step * 47f, 0f));
                    // Match the normal and magnified views from the reference
                    // travel, without changing any roots or camera positions.
                    bool aiming = step % 3 == 0;
                    eye.fieldOfView = aiming ? (step % 2 == 0 ? 16.43f : 8.26f) : 58f;
                    setScope(aiming ? eye : null);
                    float range = aiming ? 64f : 40f;
                    Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / (range * range));
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    submit(default, eye);
                    long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - started;
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    Check(layer.SubmittedTufts + layer.OutsideViewTufts <= layer.CandidateTufts,
                        "Duplicated grass instances");
                    Check(layer.SubmittedBatches == (layer.SubmittedTufts + 191) / 192,
                        "Empty or partially packed interior batch");
                    if (step >= 0)
                    {
                        if (aiming)
                        {
                            scoped++;
                            scopeCandidates += layer.ScopeCandidates;
                            scopeSkipped += layer.ScopeSkipped;
                            maxScoped = Math.Max(maxScoped, layer.SubmittedTufts);
                        }
                        candidates += layer.CandidateTufts;
                        submitted += layer.SubmittedTufts;
                        outside += layer.OutsideViewTufts;
                        batches += layer.SubmittedBatches;
                        splitTufts += layer.BulkSplitTufts;
                        allocated += bytes;
                        ticks += elapsed;
                        ++samples;
                    }
                }
            }
            var matrices = (Matrix4x4[])typeof(AarisDistantGrass).GetField("resident", Hidden).GetValue(layer);
            Check(Array.Exists(matrices, m => m.m33 == 1f), "No painted roots resident");
            CheckResidentBounds(layer, matrices);
            Debug.Log($"AARIS_GRASS_TRAVEL samples={samples} managedBytes={allocated} " +
                $"meanCpuMs={ticks * 1000d / System.Diagnostics.Stopwatch.Frequency / samples:F4}");
            Debug.Log($"AARIS_GRASS_SUBMISSION candidates={candidates} submitted={submitted} " +
                $"batches={batches} fullPatchSplitTufts={splitTufts} outside={outside}");
            Debug.Log($"AARIS_SCOPE_TRAVEL samples={scoped} maxSubmitted={maxScoped}");
            Debug.Log($"AARIS_SCOPE_PATCHES total={scopeCandidates} skipped={scopeSkipped}");
            Check(scopeCandidates > 0 && scopeSkipped > scopeCandidates / 3, "Scope clipping ineffective");
            Check(scoped > 0 && maxScoped > 0, "No scoped travel samples");
            Check(outside > 0, "No partially visible patch was trimmed");
            Check(submitted > 0 && submitted * 100 < candidates * 95,
                "Island traversal did not remove at least 5% collapsed roots");
            Check(splitTufts > 0 && splitTufts <= submitted, "Fully visible split path was not exercised");
            Check(allocated == 0, "Warmed camera callback allocated managed memory");
            CheckDescent(layer, eye, submit, setScope);
            CheckScopeReuse(layer, eye, submit, setScope, matrices.Length);
            CheckScopeMargins(layer, eye, submit);
        }
        finally
        {
            Call(layer, "OnDisable");
            Call(layer, "OnDestroy");
            Object.DestroyImmediate(eye.gameObject);
        }
    }

    // Unity compiles the linked vertex/fragment pair on both Android APIs.
    // A desktop readback alone would miss a mobile instancing regression.
    private static void CheckMobileVariants()
    {
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(
            "Assets/TerrainDemoScene_URP/ShaderGraphs/AarisDistantGrass.shader");
        Check(shader, "Missing distant grass shader");
        var sub = ShaderUtil.GetShaderData(shader).GetSubshader(0);
        Check(sub.PassCount == 2, "Expected distant grass forward and depth passes");
        foreach (var platform in new[] { ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan })
        {
            int compiled = 0;
            for (int pass = 0; pass < sub.PassCount; ++pass)
            foreach (var fog in new[] { "", "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" })
            {
                if (pass != 0 && fog.Length != 0) continue;
                string[] keywords = fog.Length == 0 ?
                    new[] { "INSTANCING_ON" } : new[] { "INSTANCING_ON", fog };
                var variant = sub.GetPass(pass).CompileVariant(ShaderType.Vertex,
                    keywords, platform, BuildTarget.Android);
                string label = platform + "/" + pass + "/" + fog;
                if (variant.Messages != null)
                    foreach (var message in variant.Messages)
                        throw new InvalidDataException(label + " " + message.message);
                Check(variant.Success && variant.ShaderData != null && variant.ShaderData.Length > 0,
                    "Missing distant grass bytecode " + label);
                compiled++;
            }
            Debug.Log($"AARIS_DISTANT_GRASS_VARIANTS platform={platform} compiled={compiled}");
        }
    }

    private static void Inspect()
    {
        int exit = 1;
        var previous = RenderTexture.active;
        float saved = Shader.GetGlobalFloat("_AarisGrassInvRangeSq");
        bool savedAsync = ShaderUtil.allowAsyncCompilation;
        RenderTexture target = null;
        Texture2D image = null;
        TerrainData data = null;
        AarisDistantGrass layer = null;
        try
        {
            string dir = Environment.GetEnvironmentVariable("AARIS_RENDER_PROBE_OUT");
            Check(!string.IsNullOrEmpty(dir) && !Directory.Exists(dir), "Use a fresh output directory");
            Directory.CreateDirectory(dir);
            ShaderUtil.allowAsyncCompilation = false;
            CheckMobileVariants();
            var world = AarisDistantGrassBake.Prepare(EditorSceneManager.GetActiveScene());
            Check(world && Layers(world).Length == 4, "Missing island tile");
            int roots = 0, bytes = 0;
            foreach (var t in Layers(world))
            {
                Check(t.offsets.Length == t.columns * t.columns + 1 && t.offsets[0] == 0 &&
                    t.offsets[t.offsets.Length - 1] == t.roots.Length, "Invalid vegetation index");
                for (int i = 1; i < t.offsets.Length; ++i)
                {
                    int length = t.offsets[i] - t.offsets[i - 1];
                    Check(length >= 0 && length % 6 == 0 && length <= 64 * 6, "Patch overflow");
                }
                roots += t.roots.Length / 6;
                Check(t.heightBands.Length == 2 * t.columns * t.columns, "Incomplete height bands");
                Check(t.scopePadding.Length == t.columns * t.columns, "Incomplete scoped bounds");
                for (int i = 0; i < t.offsets.Length - 1; ++i)
                for (int j = t.offsets[i]; j < t.offsets[i + 1]; j += 6)
                {
                    int code = t.roots[j + 5];
                    float w = (t.roots[j + 4] & 127) * (code >= 128 ? 6.4f : 1.6f) / 127f;
                    float h = code >= 128 ? (code & 63) * .05f : code * .72f / 127f;
                    float radius = Mathf.Sqrt(w * w * .55f * .55f + h * h);
                    float padding = t.scopePadding[i] / 32f;
                    Check(padding >= Mathf.Min(4f, radius + .019f) && padding <= 4f,
                        "Scoped margin clips a packed tuft or exceeds the row envelope");
                    Check(t.heightBands[i * 2] <= t.roots[j + 3] && t.roots[j + 3] <= t.heightBands[i * 2 + 1],
                        "Height band rejected a painted root");
                }
                bytes += t.roots.Length + t.offsets.Length * sizeof(int) + t.heightBands.Length + t.scopePadding.Length;
            }
            Debug.Log($"AARIS_GRASS_WORLD roots={roots} payload={bytes}");
            CheckFadeBoundaries();
            CheckMovement(world);
            var source = Terrain.activeTerrains[0];
            var prototypes = source.terrainData.detailPrototypes;
            var grass = Array.Find(prototypes, p => p.prototype &&
                p.prototype.name == "Grass_B" && p.useInstancing);
            Check(grass != null, "Missing production meadow mesh");
            var template = source.materialTemplate;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.fog = false;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.48f, .52f, .56f);
            var sun = new GameObject("Daylight").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.5f;
            sun.transform.rotation = Quaternion.Euler(48f, 28f, 0f);
            sun.shadows = LightShadows.None;
            RenderSettings.sun = sun;
            data = new TerrainData { heightmapResolution = 33, size = new Vector3(125, 10, 125) };
            data.SetDetailScatterMode(DetailScatterMode.InstanceCountMode);
            data.SetDetailResolution(64, 8);
            data.detailPrototypes = new[] { grass };
            var counts = new int[64,64];
            for (int z = 31; z <= 32; ++z)
                for (int x = 28; x < 36; ++x) counts[z,x] = 4;
            data.SetDetailLayer(0,0,0,counts);
            var go = Terrain.CreateTerrainGameObject(data);
            go.transform.position = new Vector3(-125f, 0f, -125f);
            var tile = go.GetComponent<Terrain>();
            tile.materialTemplate = template;
            tile.drawHeightmap = false;
            tile.detailObjectDensity = .85f;
            tile.detailObjectDistance = 40f;
            tile.Flush();
            layer = AarisDistantGrassBake.Prepare(scene);
            Check(layer && Layers(layer).Length == 1, "Missing test terrain");
            int count = Layers(layer)[0].roots.Length / 6;
            Check(count > 0 && count <= 16, "Unpainted cells acquired grass");
            var eye = new GameObject("Probe camera").AddComponent<Camera>();
            eye.enabled = false;
            eye.allowHDR = eye.allowMSAA = false;
            eye.aspect = Width / (float)Height;
            eye.nearClipPlane = .1f;
            eye.farClipPlane = 320f;
            eye.clearFlags = CameraClearFlags.SolidColor;
            eye.backgroundColor = Color.blue;
            target = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Default, 1);
            image = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            eye.targetTexture = target;
            Vector3 focus = go.transform.position + new Vector3(62.5f, .5f, 62.5f);
            Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / (40f * 40f));
            Shader.SetGlobalVector("_AarisLandscapeWindClock", new Vector4(.07f, .08f, 1f, 1f));

            int Sample(string label, int metres, float yaw, bool wide)
            {
                eye.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                eye.transform.position = focus - eye.transform.forward * metres;
                eye.fieldOfView = wide ? 58f : 2f * Mathf.Atan(5.7f / metres) * Mathf.Rad2Deg;
                eye.Render();
                eye.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0,0,Width,Height),0,0,false);
                int pixels = 0;
                foreach (var c in image.GetPixels32())
                {
                    if (c.r > 240 && c.b > 240 && c.g < 16) throw new InvalidDataException("Error shader");
                    if (c.r > 34 || c.g > 34 || c.b < 215) pixels++;
                }
                if (metres == 15 || metres == 30 || metres == 40 || metres == 50 || metres == 60)
                    File.WriteAllBytes(Path.Combine(dir,$"{label}-{metres}.jpg"), image.EncodeToJPG(90));
                return pixels;
            }

            int[] Sweep(string label, bool wide)
            {
                int[] pixels = Array.ConvertAll(Stops, d => Sample(label, d, 0f, wide));
                Debug.Log($"AARIS_GRASS_{label} metres={string.Join(",", Stops)} pixels={string.Join(",", pixels)}");
                return pixels;
            }
            // Hold projection, wind and the native cap fixed. Compare the
            // old single-frame switch with the largest change between two
            // consecutive images using the actual production distance step.
            void CheckZoom(string plant, int metres)
            {
                var type = typeof(AarisMobileRuntime).Assembly.GetType(
                    "Aaris.MapReview.AarisMobileWorldBudget", true);
                var step = (Func<float, float, float, float>)Delegate.CreateDelegate(
                    typeof(Func<float, float, float, float>),
                    type.GetMethod("ScopeGrassStep", BindingFlags.NonPublic | BindingFlags.Static));
                float original = Shader.GetGlobalFloat("_AarisGrassInvRangeSq");
                float native = tile.detailObjectDistance;
                tile.detailObjectDistance = 68f;
                try
                {
                    Color32[] Capture(float end)
                    {
                        Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / (end * end));
                        Check(Sample("zoom", metres, 0, false) > 0, "Empty zoom " + plant);
                        return image.GetPixels32();
                    }
                    int Difference(Color32[] a, Color32[] b)
                    {
                        int total = 0;
                        for (int i = 0; i < a.Length; i++)
                            total += Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) +
                                Math.Abs(a[i].b - b[i].b);
                        return total;
                    }
                    float end = 40f;
                    Color32[] start = Capture(end), last = start;
                    int peak = 0, steps = 0;
                    while (end < 64f && steps < 12)
                    {
                        end = step(end, 64f, 1f / 30f);
                        Color32[] current = Capture(end);
                        peak = Math.Max(peak, Difference(last, current));
                        last = current;
                        ++steps;
                    }
                    int instant = Difference(start, last);
                    Debug.Log($"AARIS_GRASS_ZOOM plant={plant} distance={metres} steps={steps} instant={instant} peak={peak}");
                    Check(end == 64f && peak > 0 && peak < instant, "Zoom discontinuity " + plant);
                }
                finally
                {
                    Shader.SetGlobalFloat("_AarisGrassInvRangeSq", original);
                    tile.detailObjectDistance = native;
                }
            }

            // Compare the same patch with equal framing. Ignore the blue
            // background and its antialiased edges. Green minus red catches
            // brown stems or neutral flowers turning into green canopies.
            void CheckPalette(string plant)
            {
                float GreenMinusRed(int metres)
                {
                    Sample(plant + "Colour", metres, 0f, false);
                    long total = 0;
                    int count = 0;
                    foreach (Color32 c in image.GetPixels32())
                    {
                        if (c.b >= 105 || c.r + c.g <= 20) continue;
                        total += c.g - c.r;
                        count++;
                    }
                    Check(count > 32, "No foreground colour for " + plant);
                    return (float)total / count;
                }
                float close = GreenMinusRed(15), distant = GreenMinusRed(45);
                Debug.Log($"AARIS_GRASS_PALETTE plant={plant} close={close:F2} far={distant:F2}");
                Check(Math.Abs(close - distant) < 10f, "Changed colour family " + plant);
                if (plant == "Bush_Twig")
                    Check(distant < 0f, "Bare branches turned green");
            }

            int[] before = Sweep("native", false);
            Call(layer, "OnEnable");
            int[] after = Sweep("mobile", false);
            CheckPalette("Grass_B");
            int[] widePixels = Sweep("wide", true);
            Check(before[1] > 100 && Math.Abs(before[1] - after[1]) < before[1] * .05f,
                "Near grass changed");
            for (int i = 0; i < Stops.Length; ++i)
            {
                if (Stops[i] >= 45) Check(before[i] == 0, "Unexpected reference geometry");
                if (Stops[i] <= 60) Check(after[i] > 0, "Hole at " + Stops[i]);
                if (Stops[i] >= 75) Check(after[i] == 0, "Outer limit exceeded");
            }
            Check(widePixels[8] > 0, "No visible grass at 50 m in the wide view");
            Check(after[8] > after[10] && after[10] > after[11], "Missing outer fade");
            foreach (int direction in new[] { 180, 90, 270, 0 })
                Check(Sample("turn" + direction, 50, direction, false) > 0, "Turn lost the patch");
            // Prolonged pressure moves the handoff inward. At 10 m the
            // entire patch remains inside the new full-density radius.
            tile.detailObjectDistance = 32f;
            Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / (32f * 32f));
            int[] compact = Sweep("compact", false);
            Check(before[0] > 100 && Math.Abs(before[0] - compact[0]) < before[0] * .05f,
                "Compact view changed near grass");
            for (int i = 0; i < Stops.Length; ++i)
            {
                if (Stops[i] <= 60) Check(compact[i] > 0, "Compact grass hole at " + Stops[i]);
                if (Stops[i] >= 75) Check(compact[i] == 0, "Compact fade extended beyond the horizon");
            }
            Check(Sample("compactWide", 50, 0, true) > 0, "Compact wide view lost its outer grass");
            // A magnified view reserves the native blades for longer.
            tile.detailObjectDistance = 68f;
            Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / 4096f);
            int[] scope = Sweep("scope", false);
            CheckZoom("Grass_B", 35);
            var setScope = (Action<Camera>)typeof(AarisDistantGrass)
                .GetMethod("SetScopeCamera", BindingFlags.Static | BindingFlags.NonPublic)
                .CreateDelegate(typeof(Action<Camera>));
            setScope(eye);
            foreach (int yaw in new[] { 0, 90, 180, 270 })
            {
                Check(Sample("wide", 140, yaw, true) == 0, "Wide view exceeded budget");
                Check(Sample("narrow", 140, yaw, false) > 0, "Missing scope scratch patch");
                Check(Sample("narrow", 220, yaw, false) > 0, "Missing long-range grass");
                Check(Sample("narrow", 275, yaw, false) == 0, "Exceeded scope limit");
            }
            setScope(null);
            Check(Sample("unscoped", 140, 0, false) == 0, "Leaked scope range to another lens");
            Call(layer, "OnDisable");
            int[] scopeNative = Sweep("scopeNative", false);
            Check(Math.Abs(scopeNative[4] - scope[4]) < scopeNative[4] * .05f,
                "Secondary layer overlapped full-size scoped grass");
            Check(scope[8] > 0 && scope[10] > 0 && scope[11] > 0 && scope[13] == 0,
                "Scoped view lost its handoff or exceeded the draw limit");
            tile.detailObjectDistance = 40f;
            Call(layer, "OnEnable");
            Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 0f);
            Check(Sample("released", 50, 0, false) == 0, "Full-range view retained proxies");
            Shader.SetGlobalFloat("_AarisGrassInvRangeSq", 1f / 1600f);
            Call(layer, "OnDisable");
            Check(Sample("disabled", 50, 0, false) == 0, "Camera callback leaked");
            Check(Shader.GetGlobalFloat("_AarisPaintedCanopies") == 0f, "Left painted bushes shortened");

            foreach (string name in new[] { "GrassDry_A", "Bush_A", "Fern_A", "Bush_Red", "Heather_B", "Bush_Twig" })
            {
                var plant = Array.Find(prototypes, p => p.prototype && p.prototype.name == name && p.useInstancing);
                Check(plant != null, "Missing production detail " + name);
                Object.DestroyImmediate(layer.gameObject);
                data.detailPrototypes = new[] { plant };
                // Keep the same 16 cells for the large red canopy. Use
                // one native bush per cell to avoid stacking four meshes
                // over a single distant root in the near-field reference.
                var planting = counts;
                if (name == "Bush_Red")
                {
                    planting = new int[64, 64];
                    for (int z = 31; z <= 32; ++z)
                        for (int x = 28; x < 36; ++x) planting[z, x] = 1;
                }
                data.SetDetailLayer(0, 0, 0, planting);
                tile.Flush();
                Debug.Log($"AARIS_GRASS_COMPARE plant={name}");
                int close = Sample(name + "Native", 10, 0, false);
                layer = AarisDistantGrassBake.Prepare(scene);
                Check(layer, "Unrepresented detail " + name);
                Call(layer, "OnEnable");
                int near = Sample(name, 10, 0, false);
                Check(close > 100 && Math.Abs(near - close) < close * .05f, "Lost close detail " + name);
                CheckPalette(name);
                int[] path = Sweep(name, false);
                for (int i = 0; i < Stops.Length; ++i)
                    if (Stops[i] <= 60) Check(path[i] > 0, "Missing " + name + " at " + Stops[i]);
                Check(path[13] == 0, "Exceeded horizon for " + name);
                CheckZoom(name, 35);
                Call(layer, "OnDisable");
            }
            Debug.Log("AARIS_DISTANT_GRASS_PASS");
            exit = 0;
        }
        catch (Exception e) { Debug.LogException(e); }
        finally
        {
            if (layer) { Call(layer, "OnDisable"); Call(layer, "OnDestroy"); }
            Shader.SetGlobalFloat("_AarisGrassInvRangeSq", saved);
            ShaderUtil.allowAsyncCompilation = savedAsync;
            RenderTexture.active = previous;
            if (image) Object.DestroyImmediate(image);
            if (target) RenderTexture.ReleaseTemporary(target);
            if (data) Object.DestroyImmediate(data);
            EditorApplication.Exit(exit);
        }
    }
}
#endif
