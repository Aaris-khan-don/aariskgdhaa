#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>Unsaved native fixture: pool saturation and surface behavior.</summary>
    [InitializeOnLoad]
    public static class AarisCombatVfxQA
    {
        private const string Session = "AarisCombatVfxQA";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        private delegate AarisCombatSurface ResolveSurface(Collider collider);
        private delegate void EmitImpact(Vector3 point, Vector3 normal, AarisCombatSurface surface, bool playerShot);
        private delegate void EmitBot(Transform shooter, Vector3 target, bool shotgun);
        private delegate bool FindCasingGround(Vector3 port, Transform shooter, out RaycastHit landing);
        private static StringBuilder report;
        private static bool runtimeError;

        static AarisCombatVfxQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Tested", false);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Exit", 1);
        }

        private static void Tick()
        {
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session, false);
                EditorApplication.Exit(SessionState.GetInt(Session + "Exit", 1));
                return;
            }
            if (SessionState.GetBool(Session + "Start", false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Start", false);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SessionState.SetBool(Session, true);
                EditorApplication.isPlaying = true;
                return;
            }
            if (!SessionState.GetBool(Session, false) || !EditorApplication.isPlaying ||
                Time.frameCount < 3 || SessionState.GetBool(Session + "Tested", false)) return;
            SessionState.SetBool(Session + "Tested", true);
            Test();
        }

        private static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            report.AppendLine("PASS " + message);
        }

        private static void Log(string text, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                runtimeError = true;
        }

        private static object Read(object target, string name) =>
            target.GetType().GetField(name, Hidden).GetValue(target);

        private static Collider Surface(GameObject root, string name, bool flesh = false)
        {
            var item = new GameObject(name);
            item.transform.SetParent(root.transform, false);
            if (flesh) item.AddComponent<AarisOfflineHealth>();
            return item.AddComponent<BoxCollider>();
        }

        private static void CheckSharedSurfaces(GameObject root, Action<bool> prewarm, ResolveSurface resolve)
        {
            var assembly = new GameObject("Timber frame");
            assembly.transform.SetParent(root.transform, false);
            var group = new GameObject("Panels");
            group.transform.SetParent(assembly.transform, false);
            var plain = Surface(group, "Left");
            var named = Surface(group, "Steel latch");
            var painted = Surface(group, "Metal plate");
            var victim = Surface(group, "Stone", true);
            var coating = new PhysicsMaterial("Dry Dirt");
            try
            {
                painted.sharedMaterial = coating;
                group.SetActive(false);
                prewarm(true);
                Check(resolve(plain) == AarisCombatSurface.Wood &&
                    resolve(named) == AarisCombatSurface.Metal &&
                    resolve(painted) == AarisCombatSurface.Dirt &&
                    resolve(victim) == AarisCombatSurface.Flesh,
                    "Inactive siblings keep separate labels, materials and receivers");
                group.name = "Grass panels";
                prewarm(true);
                Check(resolve(plain) == AarisCombatSurface.Grass &&
                    resolve(named) == AarisCombatSurface.Metal,
                    "Refreshing re-reads the nearest inherited label");
                assembly.AddComponent<AarisOfflineHealth>();
                prewarm(true);
                Check(resolve(plain) == AarisCombatSurface.Flesh &&
                    resolve(painted) == AarisCombatSurface.Flesh,
                    "A newly attached ancestor receiver takes priority over labels and material");
            }
            finally
            {
                painted.sharedMaterial = null;
                Object.Destroy(coating);
            }
        }

        private static void CheckImpactRetirement(AarisCombatImpactPool pool, Array slots, EmitImpact emit)
        {
            // Start with both rings saturated. Set elapsed deadlines without
            // waiting a frame so one local impact outlives the entire world ring.
            var deadline = slots.GetValue(0).GetType().GetField("until", Hidden);
            var tick = (Action)Delegate.CreateDelegate(typeof(Action), pool,
                typeof(AarisCombatImpactPool).GetMethod("Update", Hidden));
            for (int i = 1; i < slots.Length; i++) deadline.SetValue(slots.GetValue(i), -1f);
            tick();
            bool isolated = pool.enabled;
            for (int i = 0; i < slots.Length; i++)
            {
                object slot = slots.GetValue(i);
                isolated &= ((ParticleSystemRenderer)Read(slot, "renderer")).enabled == (i == 0);
                isolated &= ((float)deadline.GetValue(slot) != 0f) == (i == 0);
            }
            Check(isolated, "Expired impacts release only their own slots");
            deadline.SetValue(slots.GetValue(0), -1f);
            tick();
            Check(!pool.enabled, "Last impact puts the pool to sleep");
            emit(Vector3.forward, Vector3.up, AarisCombatSurface.Metal, false);
            Check(pool.enabled, "A new world hit wakes the idle pool");
            pool.enabled = false;
            bool cleared = true;
            foreach (object slot in slots)
                cleared &= (float)deadline.GetValue(slot) == 0f &&
                    !((ParticleSystemRenderer)Read(slot, "renderer")).enabled &&
                    ((ParticleSystem)Read(slot, "particles")).particleCount == 0;
            Check(cleared, "External disable clears all remaining impact particles");
        }

        private static void Test()
        {
            report = new StringBuilder("Unity " + Application.unityVersion + "\nPLAY_MODE=true\n");
            runtimeError = false;
            Application.logMessageReceived += Log;
            var root = new GameObject("Unsaved combat VFX QA");
            float previousScale = Time.timeScale;
            int exit = 1;
            try
            {
                Time.timeScale = 1f;
                var surfaces = new[] {
                    Surface(root, "Asphalt Road"), Surface(root, "Dry Dirt"),
                    Surface(root, "Short Grass"), Surface(root, "Steel Plate"),
                    Surface(root, "Physical Victim", true), Surface(root, "Wood Plank"),
                    Surface(root, "Water Surface")
                };
                Type resolverType = typeof(AarisEquippedGun).Assembly.GetType(
                    "Aaris.MapReview.AarisCombatSurfaceResolver", true);
                var prewarm = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>),
                    resolverType.GetMethod("Prewarm", Static));
                var resolve = (ResolveSurface)Delegate.CreateDelegate(typeof(ResolveSurface),
                    resolverType.GetMethod("Resolve", Static));
                CheckSharedSurfaces(root, prewarm, resolve);
                for (int i = 0; i < surfaces.Length; i++)
                    Check(resolve(surfaces[i]) == (AarisCombatSurface)i,
                        "Authored physical surface " + ((AarisCombatSurface)i));
                var streamedVictim = Surface(root, "Late streamed victim", true);
                Check(resolve(streamedVictim) == AarisCombatSurface.Flesh,
                    "Post-warm dynamic actor resolves by health component");
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 10000; i++) resolve(surfaces[i % surfaces.Length]);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(allocated == 0, "10000 cached surface lookups allocate zero managed bytes");

                var impactTemplate = Resources.Load<Material>("AarisCombatImpactTemplate");
                Check(impactTemplate != null && impactTemplate.shader != null &&
                    impactTemplate.shader.name == "Universal Render Pipeline/Particles/Unlit" &&
                    AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(impactTemplate.shader)) ==
                        "0406db5a14f94604a8c57ccfbc9f3b46",
                    "Resources impact template references the installed URP particle shader");
                report.AppendLine("IMPACT_TEMPLATE keywords=" + string.Join(",", impactTemplate.shaderKeywords) +
                    " transparent=" + impactTemplate.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT") +
                    " queue=" + impactTemplate.renderQueue + " surface=" + impactTemplate.GetFloat("_Surface") +
                    " zwrite=" + impactTemplate.GetFloat("_ZWrite") + " src=" + impactTemplate.GetFloat("_SrcBlend") +
                    " dst=" + impactTemplate.GetFloat("_DstBlend"));
                int declaredKeywordCount = 0;
                bool knownInactiveLegacyOnly = true;
                foreach (string keyword in impactTemplate.shaderKeywords)
                {
                    if (impactTemplate.shader.keywordSpace.FindKeyword(keyword).isValid) declaredKeywordCount++;
                    else knownInactiveLegacyOnly &= keyword == "_FLIPBOOKBLENDING_OFF";
                }
                // Unity's material upgrader can retain the undeclared legacy
                // flipbook-off token. It cannot select a URP program variant;
                // require the same single declared transparent keyword, and
                // reject every other unexpected declared or legacy token.
                Check(impactTemplate.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT") &&
                    declaredKeywordCount == 1 && knownInactiveLegacyOnly && impactTemplate.renderQueue == 3000 &&
                    impactTemplate.GetFloat("_Surface") == 1f && impactTemplate.GetFloat("_ZWrite") == 0f &&
                    impactTemplate.GetFloat("_SrcBlend") == 5f && impactTemplate.GetFloat("_DstBlend") == 10f,
                    "Resources template retains the transparent particle variant and alpha blend state");
                typeof(AarisCombatImpactPool).GetMethod("Prewarm", Static).Invoke(null,
                    new object[] { root.transform });
                var pool = Object.FindFirstObjectByType<AarisCombatImpactPool>();
                Check(pool != null, "Shared impact pool exists before first bullet");
                Check((bool)Read(pool, "ready"), "Impact shader and native buffers prewarmed successfully");
                var dustMaterial = (Material)Read(pool, "dustMaterial");
                var sparkMaterial = (Material)Read(pool, "sparkMaterial");
                Check(dustMaterial != null && sparkMaterial != null && dustMaterial != sparkMaterial &&
                    dustMaterial != impactTemplate && sparkMaterial != impactTemplate &&
                    dustMaterial.shader == impactTemplate.shader && sparkMaterial.shader == impactTemplate.shader &&
                    dustMaterial.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT") &&
                    sparkMaterial.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT") &&
                    dustMaterial.GetFloat("_DstBlend") == 10f && sparkMaterial.GetFloat("_DstBlend") == 1f &&
                    dustMaterial.GetFloat("_DstBlendAlpha") == 10f && sparkMaterial.GetFloat("_DstBlendAlpha") == 1f &&
                    dustMaterial.GetTexture("_BaseMap") != null &&
                    dustMaterial.GetTexture("_BaseMap") == sparkMaterial.GetTexture("_BaseMap"),
                    "Prewarmed dust and spark clones share retained shader and soft alpha without mutating template");
                pool.transform.SetParent(root.transform, true);
                var emit = (EmitImpact)Delegate.CreateDelegate(typeof(EmitImpact),
                    typeof(AarisCombatImpactPool).GetMethod("Emit", Static));
                var slots = (Array)Read(pool, "slots");
                Check(slots.Length == 12, "Impact pool has fixed 4 local plus 8 world slots");
                for (int i = 0; i < slots.Length; i++)
                {
                    var particles = (ParticleSystem)Read(slots.GetValue(i), "particles");
                    var renderer = (ParticleSystemRenderer)Read(slots.GetValue(i), "renderer");
                    Check(particles != null && particles.main.maxParticles == 5 &&
                        !renderer.enabled && renderer.sharedMaterial != null,
                        "Impact slot prewarmed and hidden " + i);
                }
                int objectCount = root.GetComponentsInChildren<Transform>(true).Length;
                for (int i = 0; i < 7; i++) emit(Vector3.forward * 3f, Vector3.back, (AarisCombatSurface)i, true);
                before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                    emit(Vector3.forward * 3f, Vector3.back, (AarisCombatSurface)(i % 7), true);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(allocated == 0, "1000 warmed local impacts allocate zero managed bytes");
                for (int i = 0; i < 1000; i++)
                    emit(Vector3.forward * 4f, Vector3.back, AarisCombatSurface.Metal, false);
                int dropped = (int)typeof(AarisCombatImpactPool).GetProperty(
                    "DroppedWorldImpacts", Hidden).GetValue(pool);
                Check(dropped == 992, "Eight world slots admit eight impacts then drop saturation");
                Check(root.GetComponentsInChildren<Transform>(true).Length == objectCount,
                    "Impact saturation keeps the exact prewarmed object count");
                int particlesLive = 0;
                for (int i = 0; i < slots.Length; i++)
                    particlesLive += ((ParticleSystem)Read(slots.GetValue(i), "particles")).particleCount;
                Check(particlesLive <= 60, "All impact particles stay within the 60-particle cap");
                Time.timeScale = 0f;
                emit(Vector3.forward, Vector3.back, AarisCombatSurface.Concrete, false);
                Time.timeScale = 1f;
                emit(new Vector3(float.NaN, 0f, 0f), Vector3.up, AarisCombatSurface.Metal, false);
                Check((int)typeof(AarisCombatImpactPool).GetProperty("DroppedWorldImpacts", Hidden).GetValue(pool) == dropped,
                    "Pause and nonfinite inputs cannot submit new effects");
                CheckImpactRetirement(pool, slots, emit);

                var botNode = new GameObject("Prewarmed bot effects QA");
                botNode.transform.SetParent(root.transform, false);
                var bots = botNode.AddComponent<AarisRivalGunfireVfx>();
                typeof(AarisRivalGunfireVfx).GetMethod("Bind", Hidden).Invoke(bots,
                    new object[] { root.transform });
                var botSlots = (Array)Read(bots, "slots");
                var casings = (Array)Read(bots, "casings");
                bool complete = botSlots.Length == 32 && casings.Length == 12;
                for (int i = 0; i < botSlots.Length; i++) complete &= botSlots.GetValue(i) != null;
                for (int i = 0; i < casings.Length; i++) complete &= casings.GetValue(i) != null;
                Check(complete, "All 32 bot tracer and 12 casing slots exist before firing");
                // Bind performs production mesh/material/static prewarming.
                // The very first casing query must also retain its capacity in
                // physically crowded geometry, without a hidden 16-hit growth.
                var supports = new Collider[24];
                for (int i = 0; i < supports.Length; i++)
                {
                    var support = new GameObject("Crowded casing support " + i);
                    support.transform.SetParent(root.transform, false);
                    support.transform.position = new Vector3(20f, 2.3f - i * .08f, 20f);
                    var collider = support.AddComponent<BoxCollider>();
                    collider.size = new Vector3(.6f, .035f, .6f);
                    supports[i] = collider;
                }
                Physics.SyncTransforms();
                var findGround = (FindCasingGround)Delegate.CreateDelegate(typeof(FindCasingGround),
                    typeof(AarisEquippedGun).GetMethod("TryFindCasingGround", Static));
                FieldInfo groundBufferField = typeof(AarisEquippedGun).GetField("casingGroundHits", Static);
                var groundBufferBefore = (RaycastHit[])groundBufferField.GetValue(null);
                var port = new Vector3(20f, 3f, 20f);
                before = GC.GetAllocatedBytesForCurrentThread();
                bool foundGround = findGround(port, null, out RaycastHit landing);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(allocated == 0, "First prewarmed casing query through 24 colliders allocates zero managed bytes");
                Check(ReferenceEquals(groundBufferBefore, groundBufferField.GetValue(null)),
                    "First crowded casing query keeps the prewarmed buffer instance");
                Check(foundGround && landing.collider == supports[0],
                    "First crowded casing query returns the nearest physical support");
                // Verify actual PhysX occupancy after the measured first call;
                // this separate probe cannot warm or resize the caller's array.
                var occupancy = new RaycastHit[32];
                int occupied = Physics.RaycastNonAlloc(new Ray(port + Vector3.up * .12f, Vector3.down),
                    occupancy, 5.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                Check(occupied == supports.Length, "Crowded casing fixture contains 24 real ray contacts");
                var botEmit = (EmitBot)Delegate.CreateDelegate(typeof(EmitBot), bots,
                    typeof(AarisRivalGunfireVfx).GetMethod("Emit", Hidden));
                objectCount = root.GetComponentsInChildren<Transform>(true).Length;
                // Native physics methods may warm on first invocation; both
                // shell materials/meshes and every slot already exist above.
                botEmit(root.transform, Vector3.forward * 8f, false);
                botEmit(root.transform, Vector3.forward * 8f, true);
                before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++) botEmit(root.transform, Vector3.forward * 8f, (i & 1) == 0);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(allocated == 0, "1000 warmed alternating bot shots allocate zero managed bytes");
                Check(root.GetComponentsInChildren<Transform>(true).Length == objectCount,
                    "Bot tracer/casing saturation never expands object count");
                Check(!runtimeError, "No runtime errors during combat VFX behavior checks");
                report.AppendLine("ANDROID_PLAYER_SHADER_STRIPPING=NOT_MEASURED");
                report.AppendLine("GPU_FIRST_DRAW_HITCH=NOT_MEASURED");
                report.AppendLine("ANDROID_GLES3_VULKAN_PERFORMANCE=NOT_MEASURED");
                exit = 0;
            }
            catch (Exception ex) { report.AppendLine("FAIL " + ex); }
            finally
            {
                Time.timeScale = previousScale;
                Application.logMessageReceived -= Log;
                Object.Destroy(root);
                report.AppendLine("RESULT=" + (exit == 0 ? "PASS" : "FAIL"));
                string folder = Path.Combine(Path.GetTempPath(), "aaris-combat-vfx-qa");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
