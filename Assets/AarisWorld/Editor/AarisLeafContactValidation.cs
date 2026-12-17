#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Native Editor/PhysX regression probe. It never enters Play Mode, writes
    // assets or saves scenes. Run after the generated source index is imported.
    public static class AarisLeafContactValidation
    {
        private const string NativeScene = "Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity";
        private const string SourceAsset = "Assets/Resources/Foliage/leaf_sources.bytes";
        private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        public static void BakeAndValidate()
        {
            AarisLeafSourceBaker.Build();
            ValidateLeafShader();
            Validate();
        }

        public static void ValidateLivingWorld()
        {
            ValidateLeafShader();
            ValidateAudioAssets();
            Validate();
        }

        // This small regression can also run independently of scene/LFS
        // hydration. Invoke the production selection and retirement helpers.
        public static void ValidateWindViewBudget()
        {
            MethodInfo corridor = NeedMethod(typeof(AarisFallingLeaves), "InFallCorridor", StaticMembers);
            MethodInfo frustum = NeedMethod(typeof(AarisFallingLeaves), "InCameraFrustum", StaticMembers);
            MethodInfo retire = NeedMethod(typeof(AarisFallingLeaves), "RetireBehindView", StaticMembers);
            bool InView(Vector3 offset, Vector3 ahead) =>
                (bool)corridor.Invoke(null, new object[] { offset, ahead, 1f });
            bool InCamera(Vector3 offset, Quaternion rotation) =>
                (bool)frustum.Invoke(null, new object[] { offset, rotation * Vector3.forward,
                    rotation * Vector3.right, rotation * Vector3.up,
                    Mathf.Tan(35f * Mathf.Deg2Rad), Mathf.Tan(35f * Mathf.Deg2Rad) * (16f / 9f) });
            bool Retired(Vector3 offset, Vector3 ahead, double now, ref double since, bool inView = false)
            {
                object[] arguments = { offset, ahead, now, inView, since };
                bool result = (bool)retire.Invoke(null, arguments);
                since = (double)arguments[4];
                return result;
            }

            Vector3 front = new Vector3(0f, 10f, 12f);
            Vector3 rear = new Vector3(0f, 10f, -12f);
            Require(InView(front, Vector3.forward) && !InView(rear, Vector3.forward),
                "rear leaves consumed the quiet visible-flight target");
            Require(!InView(front, Vector3.back) && InView(rear, Vector3.back),
                "stationary half-turn retained the previous leaf corridor");
            Require(InView(new Vector3(0f, 25f, 0f), Vector3.forward),
                "overhead fall source was excluded by its height");
            Require(!InView(new Vector3(15f, 10f, 4f), Vector3.forward),
                "offscreen side leaves consumed the visible-flight target");

            double since = -1d;
            Require(!Retired(rear, Vector3.forward, 10d, ref since) &&
                !Retired(rear, Vector3.forward, 11.19d, ref since) &&
                Retired(rear, Vector3.forward, 11.21d, ref since),
                "rear leaf grace period did not protect a brief turn or reclaim a sustained one");
            Require(!Retired(front, Vector3.forward, 11.3d, ref since) && since < 0d &&
                !Retired(rear, Vector3.forward, 12d, ref since) &&
                !Retired(rear, Vector3.forward, 13d, ref since),
                "returning to the leaf failed to reset retirement hysteresis");
            Require(!Retired(new Vector3(0f, 25f, -3.9f), Vector3.forward, 20d, ref since) && since < 0d,
                "nearby overhead leaf was recycled before the player could look up");
            since = 10d;
            Require(!Retired(rear, Vector3.zero, 20d, ref since) && since < 0d,
                "vertical camera view used an arbitrary rear direction");
            Require(InCamera(new Vector3(0f, 2f, 12f), Quaternion.identity) && !InCamera(rear, Quaternion.identity),
                "camera frustum failed to distinguish a front and rear leaf");
            foreach (float pitch in new[] { -70f, 70f })
            {
                Vector3 steepLeaf = new Vector3(0f, pitch < 0f ? 25f : -25f, -5f);
                bool visible = InCamera(steepLeaf, Quaternion.Euler(pitch, 0f, 0f));
                since = 10d;
                Require(visible && !Retired(steepLeaf, Vector3.forward, 20d, ref since, visible) && since < 0d,
                    "visible rear leaf disappeared during a steep camera pitch " + pitch);
            }
            Debug.Log("AARIS_LEAF_VIEW_BUDGET_PASS half_turn=1 rear_grace=1 reentry_reset=1 overhead=1 vertical_view=1 steep_views=2");
        }

        private static void ValidateAudioAssets()
        {
            foreach (string name in new[] { "forest_air_loop", "forest_rustle_loop", "wind_rush_loop", "grenade_boom" })
            {
                string path = "Assets/Resources/SFX/" + name + ".wav";
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                var importer = AssetImporter.GetAtPath(path) as AudioImporter;
                Require(clip != null && clip.channels == 1 && clip.length >= 0.5f &&
                    clip.frequency == 22050 && importer != null, "invalid imported living-world audio " + name);
                if (name.EndsWith("_loop", StringComparison.Ordinal))
                    Require(importer.defaultSampleSettings.compressionFormat == AudioCompressionFormat.PCM,
                        "non-PCM authored loop " + name);
            }
            Debug.Log("AARIS_LEAF_AUDIO_IMPORT_PASS clips=4 mono=4 pcm_loops=3");
        }

        private static void ValidateLeafShader()
        {
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(
                "Assets/Resources/Shaders/AarisFallingLeaves.shader");
            Require(shader != null && shader.isSupported, "leaf shader is unsupported on the Editor graphics device");
            Material template = Resources.Load<Material>("Foliage/falling_leaf_instanced");
            Require(template != null && template.shader == shader && template.enableInstancing &&
                template.GetTexture("_BaseMap") != null, "authored instanced material/atlas unavailable");
            var material = new Material(template);
            try
            {
                Require(material.passCount == 2, "leaf forward/depth pass count changed");
                for (int pass = 0; pass < material.passCount; pass++)
                    Require(material.SetPass(pass), "leaf material pass could not activate: " + pass);
                foreach (var message in ShaderUtil.GetShaderMessages(shader))
                    Require(message.severity != ShaderCompilerMessageSeverity.Error, "leaf shader compile error: " + message.message);

                var data = ShaderUtil.GetShaderData(shader).GetSubshader(0);
                int compiled = 0;
                foreach (var platform in new[] { ShaderCompilerPlatform.OpenGLCore, ShaderCompilerPlatform.GLES3x,
                    ShaderCompilerPlatform.Vulkan })
                {
                    BuildTarget target = platform == ShaderCompilerPlatform.OpenGLCore
                        ? BuildTarget.StandaloneLinux64 : BuildTarget.Android;
                    // For these backends Unity returns the linked vertex and
                    // fragment program under ShaderType.Vertex.
                    for (int pass = 0; pass < data.PassCount; pass++)
                    {
                        var result = data.GetPass(pass).CompileVariant(ShaderType.Vertex,
                            new[] { "INSTANCING_ON" }, platform, target);
                        if (result.Messages != null)
                            foreach (ShaderMessage message in result.Messages)
                                throw new InvalidOperationException(platform + " leaf shader " +
                                    message.severity + " at " + message.line + " " + message.message);
                        Require(result.Success && result.ShaderData != null && result.ShaderData.Length > 0,
                            "missing instanced leaf bytecode " + platform + " pass=" + pass);
                        compiled++;
                    }
                }
                Debug.Log("AARIS_LEAF_SHADER_EDITOR_PASS passes=" + material.passCount +
                    " variants=" + compiled + " graphics=" + SystemInfo.graphicsDeviceType);
            }
            finally { Object.DestroyImmediate(material); }
        }

        private sealed class Probe
        {
            internal readonly AarisFallingLeaves component;
            internal readonly Type motion, flight;
            private readonly MethodInfo create, plan, cacheGround;
            private readonly FieldInfo queries, exhausted, tiles, groundCount;

            internal Probe(AarisFallingLeaves component)
            {
                this.component = component;
                Type controller = typeof(AarisFallingLeaves);
                motion = controller.Assembly.GetType("Aaris.MapReview.AarisLeafMotion", true);
                flight = motion.GetNestedType("Flight", BindingFlags.NonPublic);
                create = NeedMethod(motion, "Create", StaticMembers);
                plan = NeedMethod(controller, "PlanContact", InstanceMembers);
                cacheGround = NeedMethod(controller, "CacheGroundTiles", InstanceMembers);
                queries = NeedField(controller, "physicsQueriesThisFrame");
                exhausted = NeedField(controller, "exhaustedPhysicsBudget");
                tiles = NeedField(controller, "groundTiles");
                groundCount = NeedField(controller, "groundCount");
                if (flight == null) throw new MissingMemberException("Missing production Flight type.");
            }

            internal void UseGround(Terrain terrain)
            {
                Array array = (Array)tiles.GetValue(component);
                Type tileType = array.GetType().GetElementType();
                object tile = Activator.CreateInstance(tileType);
                Set(tile, "terrain", terrain);
                Set(tile, "collider", terrain.GetComponent<TerrainCollider>());
                Set(tile, "data", terrain.terrainData);
                Set(tile, "origin", terrain.GetPosition());
                Set(tile, "size", terrain.terrainData.size);
                array.SetValue(tile, 0);
                groundCount.SetValue(component, 1);
            }

            internal int UseNativeGround()
            {
                cacheGround.Invoke(component, null);
                return (int)groundCount.GetValue(component);
            }

            internal object Flight(Vector3 position, Vector3 normal, Vector4 uv, uint seed)
            {
                return create.Invoke(null, new object[]
                {
                    position, new Vector3(0.26f, -0.03f, 0.02f),
                    new Vector3(1f, -1.30f, 0.15f), normal, uv, seed, 0.14f, Vector3.forward
                });
            }

            internal bool Plan(ref object value, out int queryCount)
            {
                // Each fixture represents a fresh frame's first planning
                // attempt. Never change Time, global wind or gameplay state.
                queries.SetValue(component, 0);
                exhausted.SetValue(component, false);
                object[] arguments = { value };
                bool accepted = (bool)plan.Invoke(component, arguments);
                value = arguments[0];
                queryCount = (int)queries.GetValue(component);
                Require(queryCount >= 0 && queryCount <= 40, "native plan exceeded shared query limit");
                return accepted;
            }

            internal bool BudgetExhausted => (bool)exhausted.GetValue(component);
        }

        private static void ValidateFullPool(AarisFallingLeaves component)
        {
            Type type = component.GetType();
            var slots = (Array)NeedField(type, "slots").GetValue(component);
            Type slotType = slots.GetType().GetElementType();
            FieldInfo state = NeedField(slotType, "state");
            Type cause = NeedField(slotType, "cause").FieldType;
            MethodInfo acquire = NeedMethod(type, "Acquire", InstanceMembers);
            object wind = Enum.Parse(cause, "Wind");
            object blast = Enum.Parse(cause, "Blast");
            try
            {
                Require(slots.Length == 32, "leaf pool capacity changed");
                for (int i = 0; i < slots.Length; i++)
                {
                    object occupied = Activator.CreateInstance(slotType);
                    state.SetValue(occupied, Enum.Parse(state.FieldType, i % 2 == 0 ? "Airborne" : "Resting"));
                    slots.SetValue(occupied, i);
                }

                Require((int)acquire.Invoke(component, new[] { wind }) == -1 &&
                    (int)acquire.Invoke(component, new[] { blast }) == -1, "full pool reused a live card");
                slots.SetValue(Activator.CreateInstance(slotType), slots.Length - 1);
                Require((int)acquire.Invoke(component, new[] { wind }) == -1 &&
                    (int)acquire.Invoke(component, new[] { blast }) == slots.Length - 1,
                    "ambient wind consumed the final combat slot");
                Debug.Log("AARIS_LEAF_POOL_PASS full=32 preserved=32 combat_reserve=1");
            }
            finally { Array.Clear(slots, 0, slots.Length); }
        }

        private static void ValidateLandingBurst(Probe probe, object flight)
        {
            // Three identical trajectories reach a flat patch together.
            // Exercise the live step, including the production retry path.
            var component = probe.component;
            Type type = component.GetType();
            var slots = (Array)Get(component, "slots");
            var begin = NeedMethod(type, "BeginFrame", InstanceMembers);
            var step = NeedMethod(type, "StepLeaf", InstanceMembers);
            object slot = Activator.CreateInstance(slots.GetType().GetElementType());
            Set(slot, "state", Enum.Parse(NeedField(slot.GetType(), "state").FieldType, "Airborne"));
            Set(slot, "position", Get(flight, "origin"));
            Set(slot, "flight", flight);
            for (int i = 0; i < 3; i++) slots.SetValue(slot, i);
            bool Landed(int index) => (bool)Get(Get(slots.GetValue(index), "flight"), "touchesGround");
            void NextFrame()
            {
                Set(component, "admissionFrame", -1);
                begin.Invoke(component, null);
            }
            try
            {
                for (int tick = 0; tick < 120 && !Landed(0); tick++)
                {
                    NextFrame();
                    for (int i = 0; i < 3; i++) step.Invoke(component, new object[] { i, .1f });
                }
                object pending = slots.GetValue(2);
                Require(Landed(0) && Landed(1) && !Landed(2) && probe.BudgetExhausted &&
                    Get(pending, "state").ToString() == "Airborne" &&
                    (float)Get(pending, "age") <= (float)Get(pending, "checkedUntil"),
                    "landing burst escaped the cap or lost its certified path");
                NextFrame();
                step.Invoke(component, new object[] { 2, .1f });
                Require(Landed(2) && !probe.BudgetExhausted, "deferred landing failed to resume");
                Debug.Log("AARIS_LEAF_LANDING_BURST_PASS same_frame=2 next_frame=1");
            }
            finally { Array.Clear(slots, 0, 3); }
        }

        [MenuItem("Aaris/Foliage/Validate Native Leaf Contacts")]
        public static void Validate()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Validate leaf contacts outside Play Mode.");
            ValidateWindViewBudget();

            Scene previousScene = SceneManager.GetActiveScene();
            PropertyInfo activeOwner = typeof(AarisFallingLeaves).GetProperty("Active", StaticMembers);
            object previousOwner = activeOwner != null ? activeOwner.GetValue(null) : null;
            Scene temporaryScene = default, nativeScene = default;
            bool openedNative = false, restoreEmptyStartup = false;
            GameObject probeObject = null, terrainObject = null, wallObject = null;
            TerrainData terrainData = null;
            Probe probe = null;
            int clearPassed = 0, maximumQueries = 0, nativeTested = 0, nativeAccepted = 0;
            try
            {
                // Unity refuses NewScene(Additive) beside an unsaved untitled
                // scene. Replace only the provably empty, clean batch-startup
                // scene; never discard an interactive or populated user scene.
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    Scene existing = SceneManager.GetSceneAt(i);
                    if (!string.IsNullOrEmpty(existing.path)) continue;
                    Require(Application.isBatchMode && SceneManager.sceneCount == 1 &&
                        existing.isLoaded && !existing.isDirty && existing.rootCount == 0,
                        "untitled user scene retained: native validation needs a saved scene or an empty clean batch startup");
                    restoreEmptyStartup = true;
                    nativeScene = EditorSceneManager.OpenScene(NativeScene, OpenSceneMode.Single);
                    openedNative = true;
                    Debug.Log("AARIS_LEAF_CONTACT_STARTUP empty_batch_scene_temporarily_replaced=1");
                    break;
                }
                temporaryScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                SceneManager.SetActiveScene(temporaryScene);
                Vector3 origin = UnoccupiedFixtureOrigin();

                probeObject = new GameObject("__Aaris_Leaf_Contact_Probe");
                probeObject.SetActive(false);
                AarisFallingLeaves component = probeObject.AddComponent<AarisFallingLeaves>();
                probe = new Probe(component);
                ValidateFullPool(component);

                terrainData = new TerrainData
                {
                    name = "__Aaris_Leaf_Contact_TerrainData", heightmapResolution = 33,
                    size = new Vector3(64f, 16f, 64f), enableHolesTextureCompression = false
                };
                terrainData.SetHeights(0, 0, new float[33, 33]);
                terrainObject = Terrain.CreateTerrainGameObject(terrainData);
                terrainObject.name = "__Aaris_Leaf_Contact_Terrain";
                terrainObject.transform.position = origin;
                Terrain terrain = terrainObject.GetComponent<Terrain>();
                terrain.drawTreesAndFoliage = false;
                terrain.Flush();
                Physics.SyncTransforms();
                probe.UseGround(terrain);
                Require(Physics.Raycast(origin + new Vector3(32f, 8f, 32f), Vector3.down,
                    out RaycastHit setupHit, 12f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    setupHit.collider == terrain.GetComponent<TerrainCollider>(), "fixture TerrainCollider is not queryable");

                // All three seed variations are broad leaves. This family had
                // the severe false rejection from its horizontal flutter radius.
                uint[] seeds = { 5872025u, 8388608u, 10905190u };
                ValidateLandingBurst(probe, probe.Flight(origin + new Vector3(16f, 4f, 24f),
                    Vector3.up, new Vector4(0f, 0f, 1f, 1f), seeds[0]));
                foreach (float height in new[] { 4f, 6f, 10f })
                    foreach (uint seed in seeds)
                    {
                        object flight = probe.Flight(origin + new Vector3(16f, height, 24f),
                            Vector3.up, new Vector4(0f, 0f, 1f, 1f), seed);
                        Require(probe.Plan(ref flight, out int used),
                            "clear broad leaf rejected at height=" + height + " seed=" + seed);
                        maximumQueries = Mathf.Max(maximumQueries, used);
                        Vector3 contact = (Vector3)Get(flight, "contactPosition");
                        Require(Mathf.Abs(contact.y - origin.y - 0.025f) <= 0.006f,
                            "flat contact lost expected surface clearance");
                        float settled = contact.y - (float)Get(flight, "settleDrop");
                        Require(Mathf.Abs(settled - origin.y - 0.003f) < 0.002f,
                            "settled card hovers above flat ground");
                        float hold = (float)Get(flight, "lifetime") - (float)Get(flight, "contactTime");
                        Require(hold >= 2.3f - 0.0001f && hold <= 3.6f + 0.0001f,
                            "ground lifetime left its authored interval");
                        clearPassed++;
                    }

                // A genuine 22° TerrainData ramp. Drive the production
                // certified path against it and check the final card tangent.
                float rise = Mathf.Tan(22f * Mathf.Deg2Rad);
                var heights = new float[33, 33];
                for (int z = 0; z < 33; z++)
                    for (int x = 0; x < 33; x++)
                        heights[z, x] = Mathf.Min(x, 19) * (2f * rise / terrainData.size.y);
                terrainData.SetHeights(0, 0, heights);
                terrain.Flush();
                Physics.SyncTransforms();
                object slope = probe.Flight(origin + new Vector3(16f, 16f, 24f), Vector3.up,
                    new Vector4(0f, 0f, 1f, 1f), seeds[1]);
                Require(probe.Plan(ref slope, out int slopeQueries), "22-degree live contact rejected");
                maximumQueries = Mathf.Max(maximumQueries, slopeQueries);
                Vector3 slopeContact = (Vector3)Get(slope, "contactPosition");
                Vector3 slopeNormal = (Vector3)Get(slope, "contactNormal");
                float expectedY = terrain.SampleHeight(slopeContact) + origin.y;
                Require(Mathf.Abs(slopeContact.y - expectedY - 0.025f) <= 0.006f,
                    "slope clearance moved away from terrain");
                float slopeGap = slopeContact.y - (float)Get(slope, "settleDrop") - expectedY;
                Require(Mathf.Abs(slopeGap - 0.003f) < 0.002f, "settled card hovers above slope");
                Require(Vector3.Dot(slopeNormal, new Vector3(-rise, 1f, 0f).normalized) > 0.999f,
                    "landed leaf is not tangent to the slope");
                Debug.Log("AARIS_LEAF_CONTACT_SLOPE_PASS angle=22 clearance=" +
                    (slopeContact.y - expectedY).ToString("F4") + " settled=" + slopeGap.ToString("F4"));
                terrainData.SetHeights(0, 0, new float[33, 33]);
                terrain.Flush();
                Physics.SyncTransforms();

                Vector3 source = origin + new Vector3(16f, 6f, 24f);
                object unobstructed = probe.Flight(source, Vector3.up, new Vector4(0f, 0f, 1f, 1f), seeds[1]);
                Require(probe.Plan(ref unobstructed, out int baselineQueries), "blocker control path rejected");
                maximumQueries = Mathf.Max(maximumQueries, baselineQueries);
                Vector3 landing = (Vector3)Get(unobstructed, "contactPosition");

                wallObject = new GameObject("__Aaris_Leaf_Contact_Wall");
                wallObject.transform.position = source + new Vector3(2.2f, 0f, 0f);
                BoxCollider wall = wallObject.AddComponent<BoxCollider>();
                wall.size = new Vector3(0.35f, 16f, 12f);
                Physics.SyncTransforms();
                object blocked = probe.Flight(source, Vector3.up, new Vector4(0f, 0f, 1f, 1f), seeds[1]);
                Require(!probe.Plan(ref blocked, out int wallQueries), "wall-crossing path was accepted");
                maximumQueries = Mathf.Max(maximumQueries, wallQueries);
                Object.DestroyImmediate(wallObject);
                wallObject = null;
                Physics.SyncTransforms();

                int resolution = terrainData.holesResolution;
                var holes = new bool[resolution, resolution];
                for (int z = 0; z < resolution; z++)
                    for (int x = 0; x < resolution; x++) holes[z, x] = true;
                int holeX = Mathf.Clamp((int)((landing.x - origin.x) / terrainData.size.x * resolution), 0, resolution - 1);
                int holeZ = Mathf.Clamp((int)((landing.z - origin.z) / terrainData.size.z * resolution), 0, resolution - 1);
                for (int z = Mathf.Max(0, holeZ - 1); z <= Mathf.Min(resolution - 1, holeZ + 1); z++)
                    for (int x = Mathf.Max(0, holeX - 1); x <= Mathf.Min(resolution - 1, holeX + 1); x++) holes[z, x] = false;
                terrainData.SetHoles(0, 0, holes);
                terrain.Flush();
                Physics.SyncTransforms();
                Require(terrainData.IsHole(holeX, holeZ), "hole fixture did not create a real terrain hole");
                object overHole = probe.Flight(source, Vector3.up, new Vector4(0f, 0f, 1f, 1f), seeds[1]);
                Require(!probe.Plan(ref overHole, out int holeQueries), "leaf landed on absent terrain");
                maximumQueries = Mathf.Max(maximumQueries, holeQueries);
                Debug.Log("AARIS_LEAF_CONTACT_SYNTHETIC_PASS clear=" + clearPassed +
                    " wall_rejected=1 hole_rejected=1 max_queries=" + maximumQueries);

                // Remove every fixture collider before sampling the actual
                // authored scene. Existing scenes and their objects stay intact.
                Object.DestroyImmediate(terrainObject);
                terrainObject = null;
                Object.DestroyImmediate(terrainData);
                terrainData = null;
                Physics.SyncTransforms();

                TextAsset asset = AssetDatabase.LoadAssetAtPath<TextAsset>(SourceAsset);
                AarisLeafSourceIndex index = AarisLeafSourceIndex.Read(asset);
                if (index == null)
                    Debug.Log("AARIS_LEAF_CONTACT_NATIVE_SKIP reason=missing_or_invalid_bake");
                else
                {
                    nativeScene = SceneManager.GetSceneByPath(NativeScene);
                    if (!nativeScene.isLoaded)
                    {
                        nativeScene = EditorSceneManager.OpenScene(NativeScene, OpenSceneMode.Additive);
                        openedNative = true;
                    }
                    Physics.SyncTransforms();
                    Require(probe.UseNativeGround() > 0, "authored scene has no supported native terrain");
                    MethodInfo getSource = NeedMethod(typeof(AarisLeafSourceIndex), "TryGet", InstanceMembers);
                    int samples = Mathf.Min(32, index.Count), nativeMaximum = 0, nativeDeferred = 0;
                    for (int n = 0; n < samples; n++)
                    {
                        int id = (int)((long)n * index.Count / samples);
                        object[] arguments = { id, null };
                        Require((bool)getSource.Invoke(index, arguments), "baked source ID lookup failed");
                        object sourceRecord = arguments[1];
                        object flight = probe.Flight((Vector3)Get(sourceRecord, "position"),
                            (Vector3)Get(sourceRecord, "normal"), (Vector4)Get(sourceRecord, "uvRect"), seeds[n % seeds.Length]);
                        if (probe.Plan(ref flight, out int used)) nativeAccepted++;
                        if (probe.BudgetExhausted) nativeDeferred++;
                        nativeMaximum = Mathf.Max(nativeMaximum, used);
                        nativeTested++;
                    }
                    Debug.Log("AARIS_LEAF_CONTACT_NATIVE_RESULT tested=" + nativeTested +
                        " accepted=" + nativeAccepted + " rejected=" + (nativeTested - nativeAccepted) +
                        " budget_deferred=" + nativeDeferred + " max_queries=" + nativeMaximum);
                    Require(nativeTested > 0 && nativeAccepted > 0,
                        "all sampled authored leaf paths were rejected; inspect native support/colliders");
                }
                Debug.Log("AARIS_LEAF_CONTACT_VALIDATION_PASS synthetic_clear=" + clearPassed +
                    " native_tested=" + nativeTested + " native_accepted=" + nativeAccepted);
            }
            catch (Exception exception)
            {
                Exception cause = exception is TargetInvocationException invocation && invocation.InnerException != null
                    ? invocation.InnerException : exception;
                Debug.LogError("AARIS_LEAF_CONTACT_VALIDATION_FAIL " + cause.Message);
                throw;
            }
            finally
            {
                // An inactive non-ExecuteAlways probe should never take the
                // runtime singleton. Restore the pre-creation owner defensively.
                if (activeOwner != null && probeObject != null &&
                    ReferenceEquals(activeOwner.GetValue(null), probeObject.GetComponent<AarisFallingLeaves>()))
                    activeOwner.GetSetMethod(true)?.Invoke(null, new[] { previousOwner });
                if (wallObject != null) Object.DestroyImmediate(wallObject);
                if (terrainObject != null) Object.DestroyImmediate(terrainObject);
                if (terrainData != null) Object.DestroyImmediate(terrainData);
                if (probeObject != null) Object.DestroyImmediate(probeObject);
                if (previousScene.IsValid() && previousScene.isLoaded) SceneManager.SetActiveScene(previousScene);
                if (temporaryScene.IsValid() && temporaryScene.isLoaded)
                    EditorSceneManager.CloseScene(temporaryScene, true);
                bool nativeLoaded = openedNative && nativeScene.IsValid() && nativeScene.isLoaded;
                if (nativeLoaded && nativeScene.isDirty)
                {
                    // Unexpected authored-scene changes must remain available
                    // for inspection, never be silently discarded by cleanup.
                    Debug.LogError("AARIS_LEAF_CONTACT_VALIDATION_FAIL authored_scene_became_dirty_and_was_retained");
                    throw new InvalidOperationException("Authored scene became dirty during validation and was retained without saving.");
                }
                if (restoreEmptyStartup)
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                else if (nativeLoaded)
                    EditorSceneManager.CloseScene(nativeScene, true);
                Physics.SyncTransforms();
            }
        }

        private static Vector3 UnoccupiedFixtureOrigin()
        {
            // Keep centimetre-scale Y coordinates while separating temporary
            // fixtures from the authored world without disabling its colliders.
            Physics.SyncTransforms();
            Vector3[] candidates = { new Vector3(12000f, 0f, 12000f), new Vector3(16000f, 0f, 12000f),
                new Vector3(12000f, 0f, 16000f), new Vector3(20000f, 0f, 20000f) };
            foreach (Vector3 origin in candidates)
                if (!Physics.CheckBox(origin + new Vector3(32f, 8f, 32f), new Vector3(36f, 20f, 36f),
                    Quaternion.identity, Physics.AllLayers, QueryTriggerInteraction.Ignore)) return origin;
            throw new InvalidOperationException("No unoccupied bounded fixture location was available.");
        }

        private static FieldInfo NeedField(Type type, string name) =>
            type.GetField(name, InstanceMembers) ?? throw new MissingFieldException(type.FullName, name);

        private static MethodInfo NeedMethod(Type type, string name, BindingFlags flags) =>
            type.GetMethod(name, flags) ?? throw new MissingMethodException(type.FullName, name);

        private static object Get(object value, string field) => NeedField(value.GetType(), field).GetValue(value);
        private static void Set(object value, string field, object next) => NeedField(value.GetType(), field).SetValue(value, next);
        private static void Require(bool pass, string message)
        {
            if (!pass) throw new InvalidOperationException(message);
        }
    }
}
#endif
