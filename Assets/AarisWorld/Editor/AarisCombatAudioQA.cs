#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Unsaved native fixture. Tests reservations and actual accepted dispatch;
    // neither a DSP recording nor handset latency/clipping certification.
    [InitializeOnLoad]
    public static class AarisCombatAudioQA
    {
        private const string Session = "AarisCombatAudioQA";
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Methods = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-combat-audio-qa");
        private static StringBuilder report;
        private static int errors, warnings;
        private delegate void PlayCue(string key, Vector3 point, float volume, float pitch, bool world);
        private delegate int ChooseVoice(int start, int count, int cursor, int priority, bool minor, double now);
        private delegate int Priority(string key, bool local, float distance);
        private delegate string Number(int value);
        private delegate void Footstep(int slot, Transform actor, Vector3 position, bool grounded, float distanceSquared, float now);
        private delegate string SurfaceCue(Collider ground, Vector3 contact);
        private delegate AarisCombatSurface ResolveSurface(Collider ground);
        private delegate bool PrepareHouse(Matrix4x4 worldToLocal, Bounds bounds);
        private delegate bool PreparedHouseRay(Ray ray, float maximumDistance, out float distance);

        static AarisCombatAudioQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            Directory.CreateDirectory(Output);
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

        private static object Read(object value, string name) => value.GetType().GetField(name, Fields).GetValue(value);
        private static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
            report.AppendLine("PASS " + message);
        }
        private static void Log(string text, string stack, LogType type)
        {
            if (type == LogType.Warning) warnings++;
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors++;
        }
        private static int Index(string[] keys, string key, int first = 0)
        {
            for (int i = first; i < keys.Length; i++) if (keys[i] == key) return i;
            return -1;
        }
        private static void Reset(AarisAudioDirector audio, AudioSource[] voices, string[] keys, double[] until)
        {
            foreach (AudioSource voice in voices) { voice.Stop(); voice.loop = false; }
            Array.Clear(keys, 0, keys.Length);
            Array.Clear(until, 0, until.Length);
            Array.Clear((double[])Read(audio, "worldVoiceUntil"), 0, voices.Length);
            Array.Clear((bool[])Read(audio, "explosionVoice"), 0, voices.Length);
        }

        private static void VerifyLobbyMusic(AudioListener existing)
        {
            var root = new GameObject("Temporary lobby music QA");
            try
            {
                Type lobbyType = typeof(AarisThirdPersonPlayer).Assembly.GetType("Aaris.MapReview.AarisLobby", true);
                var lobby = (Behaviour)root.AddComponent(lobbyType);
                lobbyType.GetField("lobbyOpened", Fields).SetValue(lobby, true);
                AudioClip local = Resources.Load<AudioClip>("SFX/lobby_ambience_loop");
                Check(local != null && local.samples > 22050, "Original lobby music imported locally");
                lobbyType.GetMethod("InstallLobbyMusic", Fields).Invoke(lobby, new object[] { local });
                var music = (AudioSource)Read(lobby, "lobbyMusic");
                Check(music != null && music.clip == local && music.loop && music.spatialBlend == 0f &&
                    root.GetComponent<AudioListener>() == null, "Lobby reuses live camera listener");
                existing.enabled = false;
                lobbyType.GetMethod("ResumeLobbyMusic", Fields).Invoke(lobby, null);
                AudioListener owned = root.GetComponent<AudioListener>();
                Check(owned != null && owned.isActiveAndEnabled, "Disabled external listener cannot silence lobby");
                lobby.enabled = false;
                Check(!owned.enabled && !music.isPlaying, "Lobby disable releases its sound and listener");
                existing.enabled = true;
                lobby.enabled = true;
                Check(!owned.enabled && root.GetComponents<AudioSource>().Length == 1,
                    "Lobby resume reuses audio source without duplicate listener");
                existing.enabled = false;
                lobby.SendMessage("OnApplicationPause", true);
                lobby.SendMessage("OnApplicationPause", false);
                Check(owned.isActiveAndEnabled && root.GetComponents<AudioSource>().Length == 1,
                    "Lobby pause/resume restores sound routing");
            }
            finally
            {
                Object.DestroyImmediate(root);
                existing.enabled = true;
            }
        }

        private static void VerifyEngineMix(AarisAudioDirector audio, Dictionary<string, AudioClip> clips)
        {
            var root = new GameObject("Temporary vehicle engine audio QA");
            AudioSource engine = (AudioSource)Read(audio, "engineLoop");
            var audioVehicle = typeof(AarisAudioDirector).GetField("vehicle", Fields);
            var tick = typeof(AarisAudioDirector).GetMethod("TickVehicle", Fields);
            object oldVehicle = audioVehicle.GetValue(audio);
            int sources = audio.GetComponentsInChildren<AudioSource>(true).Length;
            try
            {
                var carObject = new GameObject("Audio test car");
                carObject.transform.SetParent(root.transform);
                carObject.transform.position = Vector3.right * 20f;
                var car = carObject.AddComponent<AarisVehicleMotor>();
                Rigidbody body = carObject.GetComponent<Rigidbody>();
                body.useGravity = false;
                typeof(AarisVehicleMotor).GetField("body", Fields).SetValue(car, body);
                typeof(AarisVehicleMotor).GetField("topSpeed", Fields).SetValue(car, 25f);
                var seat = new GameObject("Audio test driver");
                seat.transform.SetParent(root.transform);
                var session = seat.AddComponent<AarisVehicleSession>();
                typeof(AarisVehicleSession).GetField("car", Fields).SetValue(session, car);
                typeof(AarisVehicleMotor).GetField("driver", Fields).SetValue(car, session);
                audioVehicle.SetValue(audio, session);
                void Pump(int frames)
                {
                    for (int i = 0; i < frames; i++) tick.Invoke(audio, new object[] { true, .15f });
                }

                Check(clips.TryGetValue("car_engine_loop", out AudioClip clip) && clip != null &&
                    clip.channels == 1 && clip.samples > 22050, "Original single vehicle engine clip is resident");
                Pump(3);
                float idlePitch = engine.pitch;
                Check(engine.clip == clip && engine.loop && engine.spatialBlend == 0f &&
                    engine.volume > .01f && engine.priority == 48,
                    "Idle engine is audible on protected 2D local source even without tyre slip");
                car.SetInput(1f, 0f);
                body.linearVelocity = car.transform.forward * 5f;
                Pump(3);
                Check(car.ThrottleInput == 1f && car.SpeedMetresPerSecond > 4f &&
                    engine.pitch > idlePitch + .1f && engine.volume > .01f,
                    "Actual throttle and Rigidbody motion increase engine RPM without skid dependency");
                engine.Stop();
                engine.clip = null; // emulate lost clip/native audio playback
                Pump(1);
                Check(engine.clip == clip && engine.volume > .01f &&
                    audio.GetComponentsInChildren<AudioSource>(true).Length == sources,
                    "Engine restarts after interruption without creating another source");
                car.ApplyDamage(AarisVehicleMotor.MaximumHealth, null);
                Pump(5);
                Check(car.IsWrecked && engine.volume == 0f && !engine.isPlaying,
                    "Destroyed car fades to silence and cannot restart its engine");
            }
            finally
            {
                audioVehicle.SetValue(audio, oldVehicle);
                engine.Stop();
                engine.volume = 0f;
                Object.DestroyImmediate(root);
            }
        }

        private static void VerifyGrenadeMix(AarisAudioDirector audio, AudioSource[] voices,
            string[] keys, double[] until, Dictionary<string, AudioClip> clips, PlayCue play)
        {
            foreach (string key in new[] { "grenade_pin", "grenade_throw", "grenade_bounce", "grenade_boom", "grenade_tick", "vehicle_boom" })
                Check(clips.TryGetValue(key, out AudioClip clip) && clip != null && clip.channels == 1 &&
                    clip.samples > 500, "Imported mono grenade cue " + key);

            Vector3 release = new Vector3(1f, 1f, 2f);
            AarisAudioDirector.GrenadeTick(release);
            int tick = Index(keys, "grenade_tick", 6);
            Check(tick >= 6 && voices[tick].clip == clips["grenade_tick"] &&
                voices[tick].transform.position == release, "Resident world-space fuse tick");
            Reset(audio, voices, keys, until);
            AudioClip originalTick = clips["grenade_tick"];
            clips["grenade_tick"] = null;
            AarisAudioDirector.GrenadeTick(release);
            tick = Index(keys, "grenade_tick", 6);
            Check(tick >= 6 && voices[tick].clip != null, "Fuse remains audible before clip import");
            clips["grenade_tick"] = originalTick;
            Reset(audio, voices, keys, until);
            AarisAudioDirector.VehicleExplosion(release);
            int wreck = Index(keys, "vehicle_boom", 6);
            Check(wreck >= 6 && voices[wreck].clip == clips["vehicle_boom"] &&
                voices[wreck].clip != clips["grenade_boom"] &&
                ((bool[])Read(audio, "explosionVoice"))[wreck] &&
                voices[wreck].rolloffMode == AudioRolloffMode.Linear, "Distinct protected vehicle blast");
            Reset(audio, voices, keys, until);
            AudioClip vehicleClip = clips["vehicle_boom"];
            clips["vehicle_boom"] = null;
            AarisAudioDirector.VehicleExplosion(release);
            wreck = Index(keys, "vehicle_boom", 6);
            Check(wreck >= 6 && voices[wreck].clip == clips["grenade_boom"], "Wreck fallback preserves blast");
            clips["vehicle_boom"] = vehicleClip;
            Reset(audio, voices, keys, until);
            AudioClip original = clips["grenade_throw"];
            clips["grenade_throw"] = null;
            AarisAudioDirector.GrenadeThrow(release);
            int early = Index(keys, "grenade_throw", 6);
            Check(early >= 6 && voices[early].clip == clips["jump_whoosh"],
                "Early release uses a resident cue before Android streaming completes");
            clips["grenade_throw"] = original;
            Reset(audio, voices, keys, until);
            for (int i = 0; i < 8; i++) play("ar_shot", Vector3.right * (55 + i), .9f, 1f, true);
            play("step_dirt", Vector3.forward * 7f, .5f, 1f, true);
            AarisAudioDirector.GrenadeThrow(release);
            int launch = Index(keys, "grenade_throw", 6);
            Check(launch >= 6 && launch < 14 && voices[launch].transform.position == release &&
                voices[launch].clip == original && voices[launch].volume > .10f &&
                voices[launch].rolloffMode == AudioRolloffMode.Linear,
                "Immediate world-space release survives eight simultaneous distant shots");
            AarisAudioDirector.GrenadeBounce(release, 1.2f);
            Check(Index(keys, "grenade_bounce") < 0, "No resting contact sound");
            Vector3 contact = new Vector3(4f, 0f, 9f);
            AarisAudioDirector.GrenadeBounce(contact, 9f);
            AarisAudioDirector.GrenadeExplosion(contact);
            int impact = Index(keys, "grenade_bounce", 6);
            int boom = Index(keys, "grenade_boom", 6);
            Check(impact >= 6 && impact < 14 && boom >= 6 && boom < 14 &&
                voices[impact].clip == clips["grenade_bounce"] && voices[impact].transform.position == contact &&
                voices[boom].clip == clips["grenade_boom"] && voices[boom].maxDistance == 76f &&
                voices[boom].rolloffMode == AudioRolloffMode.Linear && voices[boom].volume > 0f &&
                Index(keys, "step_dirt") >= 14 && keys[launch] == "grenade_throw",
                "Contact, protected blast and launch coexist without taking a footstep slot");
            float sum = 0f;
            for (int i = 0; i < voices.Length; i++)
                if (keys[i] != null) sum += voices[i].volume;
            Check(sum <= .8801f, "Grenade and combat sources stay within the existing combined gain ceiling");
            Reset(audio, voices, keys, until);
            AarisAudioDirector.GrenadeBounce(Vector3.right * 43f, 10f);
            AarisAudioDirector.GrenadeExplosion(Vector3.right * 76f);
            Check(Index(keys, "grenade_boom") < 0 && Index(keys, "grenade_bounce") < 0,
                "Inaudible events leave spatial channels free");
        }

        private static void TraceHouseContact(string label, AarisBattleRoyaleHouseGeometry.Result geometry,
            MeshCollider collider, AarisArchitecturalCover cover, Vector3 point, SurfaceCue surfaceAt,
            ResolveSurface resolve)
        {
            var ray = new Ray(point + Vector3.up * .35f, Vector3.up);
            var preparedRay = (PreparedHouseRay)Delegate.CreateDelegate(typeof(PreparedHouseRay), cover,
                typeof(AarisArchitecturalCover).GetMethod("RaycastPrepared", Fields));
            bool cached = preparedRay(ray, 12f, out float cachedDistance);
            bool native = collider.Raycast(ray, out RaycastHit roofHit, 12f);
            int shapeIndex = -1;
            float nearest = 12f;
            // Diagnostic-only recipe inspection, outside allocation measures.
            // This fixture has unit world scale; inverse rotations preserve
            // ray distance when identifying the nearest actual solid box.
            for (int i = 0; i < geometry.solids.Length; i++)
            {
                var solid = geometry.solids[i];
                Matrix4x4 inverse = Matrix4x4.Rotate(Quaternion.Inverse(solid.rotation)) *
                    Matrix4x4.Translate(-solid.center) * collider.transform.worldToLocalMatrix;
                var local = new Ray(inverse.MultiplyPoint3x4(ray.origin), inverse.MultiplyVector(ray.direction));
                if (new Bounds(Vector3.zero, solid.size).IntersectRay(local, out float distance) &&
                    distance >= 0f && distance <= nearest)
                { nearest = distance; shapeIndex = i; }
            }
            report.AppendLine("HOUSE_CONTACT " + label + " point=" + point.ToString("F4") +
                " material=" + resolve(collider) + " cue=" + surfaceAt(collider, point) +
                " prepared=" + cached + " preparedDistance=" + cachedDistance +
                " native=" + native + " nativeDistance=" + (native ? roofHit.distance : -1f) +
                " nativeTriangle=" + (native ? roofHit.triangleIndex : -1) + " shape=" + shapeIndex);
            if (shapeIndex >= 0)
            {
                var solid = geometry.solids[shapeIndex];
                report.AppendLine("HOUSE_SOLID " + label + " center=" + solid.center.ToString("F4") +
                    " size=" + solid.size.ToString("F4") + " rotation=" + solid.rotation.ToString("F4"));
            }
        }

        private static void VerifyIndoorFootsteps(AarisAudioDirector audio, Footstep footstep,
            AudioSource[] voices, string[] keys, double[] until, Action<bool> prewarmSurface, Type resolver)
        {
            GameObject home = null, walker = null, legacy = null;
            AarisBattleRoyaleHouseGeometry.Result geometry = null;
            try
            {
                // Use the production baked-house recipe: the outside entry
                // ramp, inside floor and real ceiling share one MeshCollider.
                geometry = AarisBattleRoyaleHouseGeometry.Build(
                    new AarisBattleRoyaleHouseGeometry.Specification {
                        style = 1, variant = 0, width = 8f, depth = 10f, scale = 1f
                    });
                home = new GameObject("Temporary native house audio QA");
                home.transform.position = Vector3.forward * 20f;
                var collider = home.AddComponent<MeshCollider>();
                collider.sharedMesh = geometry.collision;
                var cover = home.AddComponent<AarisArchitecturalCover>();
                var shapes = new AarisArchitecturalCover.BoxShape[geometry.solids.Length];
                for (int i = 0; i < shapes.Length; i++)
                {
                    var solid = geometry.solids[i];
                    shapes[i] = new AarisArchitecturalCover.BoxShape(solid.center, solid.size, solid.rotation);
                }
                cover.SetShapes(shapes);
                var prepare = (PrepareHouse)Delegate.CreateDelegate(typeof(PrepareHouse), cover,
                    typeof(AarisArchitecturalCover).GetMethod("PrepareCachedGeometry", Fields));
                Check(prepare(home.transform.worldToLocalMatrix, geometry.collision.bounds),
                    "Native house collision metadata is prepared before testing footfalls");
                Vector3[] entry = null, shelteredFront = null;
                for (int i = 0; i < geometry.traversalRoutes.Length; i++)
                    if (geometry.traversalRoutes[i].kind == "back_entry")
                        entry = geometry.traversalRoutes[i].points;
                    else if (geometry.traversalRoutes[i].kind == "front_entry")
                        shelteredFront = geometry.traversalRoutes[i].points;
                Check(entry != null && entry.Length >= 3 && shelteredFront != null,
                    "Production house has an uncovered back entry and a sheltered front route");
                // GabledFarmhouse deliberately roofs its FRONT porch. The
                // back entry extends beyond the main roof overhang and gives
                // a genuinely uncovered point on this same collision mesh.
                Vector3 inward = Vector3.ProjectOnPlane(entry[1] - entry[0], Vector3.up).normalized;
                Vector3 outside = home.transform.TransformPoint(entry[0] + inward * .12f + Vector3.right * .4f);
                Vector3 inside = home.transform.TransformPoint(entry[1] + inward * .24f + Vector3.right * .4f);
                Vector3 front = home.transform.TransformPoint(shelteredFront[0] + Vector3.forward * .12f + Vector3.right * .4f);

                // The legacy modular fallback's tallest current plan is
                // 10.244 m. Its floor/roof boxes share an owned-mesh parent.
                legacy = new GameObject("Temporary legacy modular house audio QA");
                legacy.transform.position = new Vector3(-15f, 0f, 20f);
                legacy.AddComponent<AarisOwnedMeshCleanup>();
                var floorObject = new GameObject("Legacy floor audio QA");
                floorObject.transform.SetParent(legacy.transform, false);
                floorObject.transform.localPosition = Vector3.down * .1f;
                floorObject.transform.localScale = new Vector3(8f, .2f, 10f);
                var legacyFloor = floorObject.AddComponent<BoxCollider>();
                var roofObject = new GameObject("Legacy roof audio QA");
                roofObject.transform.SetParent(legacy.transform, false);
                roofObject.transform.localPosition = Vector3.up * 9.804f;
                roofObject.transform.localScale = new Vector3(8f, .12f, 10f);
                var legacyRoof = roofObject.AddComponent<BoxCollider>();
                Physics.SyncTransforms();
                prewarmSurface(true);
                bool outsideSupported = Physics.Raycast(outside + Vector3.up * .4f, Vector3.down,
                    out RaycastHit outdoorHit, 1.6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                bool insideSupported = Physics.Raycast(inside + Vector3.up * .4f, Vector3.down,
                    out RaycastHit indoorHit, 1.6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                Check(outsideSupported && insideSupported &&
                    outdoorHit.collider == collider && indoorHit.collider == collider,
                    "Actual outside ramp and inside floor contact the same native house MeshCollider");
                var surfaceAt = (SurfaceCue)Delegate.CreateDelegate(typeof(SurfaceCue),
                    typeof(AarisAudioDirector).GetMethod("FootstepSurfaceAt", Methods));
                var resolve = (ResolveSurface)Delegate.CreateDelegate(typeof(ResolveSurface),
                    resolver.GetMethod("Resolve", Methods));
                TraceHouseContact("uncovered-back-entry", geometry, collider, cover, outdoorHit.point, surfaceAt, resolve);
                TraceHouseContact("covered-back-room", geometry, collider, cover, indoorHit.point, surfaceAt, resolve);
                bool frontSupported = collider.Raycast(new Ray(front + Vector3.up * .4f, Vector3.down),
                    out RaycastHit frontHit, 1.6f);
                TraceHouseContact("sheltered-front-entry", geometry, collider, cover,
                    frontSupported ? frontHit.point : front, surfaceAt, resolve);
                Check(frontSupported && surfaceAt(collider, frontHit.point) == "step_indoor",
                    "The production farmhouse's sheltered front porch correctly retains its covered cue");
                Check(resolve(collider) == AarisCombatSurface.Concrete &&
                    surfaceAt(collider, outdoorHit.point) == "step_road" &&
                    surfaceAt(collider, indoorHit.point) == "step_indoor" &&
                    surfaceAt(collider, outdoorHit.point) == "step_road" &&
                    resolve(collider) == AarisCombatSurface.Concrete,
                    "Shared support switches outside/inside/outside audio by position while impact VFX stays Concrete");

                Reset(audio, voices, keys, until);
                // This separate contact fixture begins a fresh admission
                // window; the existing same-frame two-probe test runs above.
                typeof(AarisAudioDirector).GetField("rivalStepFrame", Fields).SetValue(audio, -1);
                walker = new GameObject("Temporary house walking contact");
                Vector3 start = outdoorHit.point - Vector3.right * .8f;
                walker.transform.position = start;
                float now = Time.time;
                footstep(20, walker.transform, start, true, start.sqrMagnitude, now);
                walker.transform.position = outdoorHit.point;
                footstep(20, walker.transform, outdoorHit.point, true, outdoorHit.point.sqrMagnitude, now + .3f);
                Check(Index(keys, "step_road", 14) >= 14,
                    "Accepted rival walking on the actual uncovered house ramp uses road Foley");
                walker.transform.position = indoorHit.point;
                footstep(20, walker.transform, indoorHit.point, true, indoorHit.point.sqrMagnitude, now + .6f);
                int indoorVoice = Index(keys, "step_indoor", 14);
                Check(indoorVoice >= 14 && voices[indoorVoice].clip == ((AudioClip[])Read(audio, "combatCueClips"))[4] &&
                    (int)Read(audio, "rivalStepAdmissions") == 2,
                    "The next admitted rival footfall inside that same collider uses the distinct indoor cue");
                Check(surfaceAt(legacyFloor, legacy.transform.position) == "step_indoor",
                    "Bounded same-owner fallback reaches the tallest authored modular ceiling");
                legacyRoof.enabled = false;
                Check(surfaceAt(legacyFloor, legacy.transform.position) == "step_road",
                    "Legacy floor without its same-owner roof keeps outdoor concrete Foley");
                legacyRoof.enabled = true;

                // Delegates, geometry and native physics are all warmed before
                // measuring. No reflection or setup work occurs in this loop.
                surfaceAt(collider, outdoorHit.point);
                surfaceAt(collider, indoorHit.point);
                surfaceAt(legacyFloor, legacy.transform.position);
                Vector3 legacyContact = legacy.transform.position;
                long before = GC.GetAllocatedBytesForCurrentThread();
                int indoor = 0, outdoor = 0;
                for (int i = 0; i < 384; i++)
                {
                    int kind = i % 3;
                    string cue = kind == 0 ? surfaceAt(collider, outdoorHit.point) :
                        kind == 1 ? surfaceAt(collider, indoorHit.point) : surfaceAt(legacyFloor, legacyContact);
                    if (cue == "step_indoor") indoor++;
                    if (cue == "step_road") outdoor++;
                }
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                report.AppendLine("POINT_AWARE_FOOTSTEP_MANAGED_BYTES=" + bytes);
                Check(indoor == 256 && outdoor == 128 && bytes == 0,
                    "384 warmed authored/legacy footstep classifications allocate zero managed bytes");
                Reset(audio, voices, keys, until);
            }
            finally
            {
                if (walker != null) Object.DestroyImmediate(walker);
                if (legacy != null) Object.DestroyImmediate(legacy);
                if (home != null) Object.DestroyImmediate(home);
                AarisBattleRoyaleHouseGeometry.Destroy(geometry);
            }
        }

        private static void Test()
        {
            report = new StringBuilder("Unity " + Application.unityVersion + "\nPLAY_MODE=true\n");
            errors = warnings = 0;
            Application.logMessageReceived += Log;
            GameObject actor = null, enemy = null, floor = null;
            AudioClip testClip = null;
            int exit = 1;
            float oldScale = Time.timeScale;
            try
            {
                Time.timeScale = 1f;
                actor = new GameObject("Temporary audio QA actor");
                actor.AddComponent<AudioListener>();
                AarisAudioDirector audio = actor.AddComponent<AarisAudioDirector>();
                var voices = (AudioSource[])Read(audio, "voices");
                var filters = (AudioLowPassFilter[])Read(audio, "voiceFilters");
                var keys = (string[])Read(audio, "voiceKeys");
                var until = (double[])Read(audio, "voiceUntil");
                var starts = (double[])Read(audio, "voiceStartedAt");
                var priorities = (int[])Read(audio, "voicePriorities");
                var explosions = (bool[])Read(audio, "explosionVoice");
                var cues = (AudioClip[])Read(audio, "combatCueClips");
                var play = (PlayCue)Delegate.CreateDelegate(typeof(PlayCue), audio,
                    typeof(AarisAudioDirector).GetMethod("OneShot", Fields));
                var choose = (ChooseVoice)Delegate.CreateDelegate(typeof(ChooseVoice), audio,
                    typeof(AarisAudioDirector).GetMethod("SelectVoice", Fields));
                var priority = (Priority)Delegate.CreateDelegate(typeof(Priority),
                    typeof(AarisAudioDirector).GetMethod("CombatCuePriority", Methods));
                var number = (Number)Delegate.CreateDelegate(typeof(Number),
                    typeof(AarisWeaponHUD).GetMethod("AmmoNumber", Methods));
                var footstep = (Footstep)Delegate.CreateDelegate(typeof(Footstep),
                    typeof(AarisAudioDirector).GetMethod("RivalFootstep", Methods));
                Check(voices.Length == 16 && cues.Length == 5, "Fixed combat sources and five original cues are prewarmed");
                var observeClock = (Action<double>)Delegate.CreateDelegate(typeof(Action<double>), audio,
                    typeof(AarisAudioDirector).GetMethod("ObserveAudioClock", Fields));
                observeClock(400d);
                var worldUntil = (double[])Read(audio, "worldVoiceUntil");
                keys[6] = "grenade_boom";
                starts[6] = 400d;
                explosions[6] = true;
                until[6] = worldUntil[6] = 403d;
                Check(choose(6, 1, 6, 100, true, 400d) < 0, "Initial DSP attack reservation");
                observeClock(0d);
                Check(choose(6, 1, 6, 100, true, 0d) == 6 && !explosions[6] && keys[6] == null &&
                    until[6] == 0d && worldUntil[6] == 0d && (double)Read(audio, "nextWorldMixAt") == 0d,
                    "DSP reset releases stopped sources and obsolete mix deadlines");
                play("hit_tick", Vector3.zero, 1f, float.NaN, false);
                play("hit_tick", Vector3.zero, float.NaN, 1f, false);
                Check(keys[0] == null && until[0] == 0d, "Invalid audio pitch and gain cannot reserve a voice");
                for (int i = 0; i < voices.Length; i++)
                    Check(voices[i] != null && voices[i].spatialBlend == (i < 6 ? 0f : 1f) &&
                        (i < 6 ? filters[i] == null : filters[i] != null), "Prewarmed source routing " + i);
                foreach (AudioClip cue in cues)
                {
                    Check(cue != null && cue.channels == 1 && cue.frequency == 22050 && cue.samples <= 2700,
                        "Short resident mono cue " + cue.name);
                    var samples = new float[cue.samples]; cue.GetData(samples, 0);
                    bool audible = false, finite = true;
                    for (int i = 0; i < samples.Length; i++)
                    { audible |= Mathf.Abs(samples[i]) > .001f; finite &= !float.IsNaN(samples[i]) && Mathf.Abs(samples[i]) <= .72f; }
                    Check(audible && finite && samples[0] == 0f && samples[samples.Length - 1] == 0f,
                        "Finite original cue with quiet boundaries " + cue.name);
                }
                // A deterministic resident fixture separates dispatch policy
                // from source-asset availability and optional Foley imports.
                testClip = AudioClip.Create("Temporary audio dispatch fixture", 2205, 1, 22050, false);
                var fixtureData = new float[2205];
                for (int i = 1; i < fixtureData.Length - 1; i++) fixtureData[i] = Mathf.Sin(i * .07f) * .12f;
                testClip.SetData(fixtureData, 0);
                var clips = (Dictionary<string, AudioClip>)Read(audio, "clips");
                VerifyGrenadeMix(audio, voices, keys, until, clips, play);
                VerifyLobbyMusic(actor.GetComponent<AudioListener>());
                VerifyEngineMix(audio, clips);
                Reset(audio, voices, keys, until);
                clips["ar_shot"] = clips["step_dirt"] = clips["step_road"] =
                    clips["grenade_boom"] = clips["shell_drop"] = testClip;
                string gameplayRng = JsonUtility.ToJson(UnityEngine.Random.state);
                AarisAudioDirector.GunShot("AR", "AssaultRifle", Vector3.zero);
                Check(Index(keys, "ar_shot") >= 1 && Index(keys, "ar_shot") <= 2,
                    "Own gun uses only its protected tail voices");
                AarisAudioDirector.HitConfirmed(actor, false);
                AarisAudioDirector.HitConfirmed(actor, true);
                AarisAudioDirector.HitConfirmed(actor, false);
                Check(keys[0] == "headshot_crack" && voices[0].clip == cues[1],
                    "Accepted headshot upgrades body tick and survives later body pellets");
                // Select directly against the real accepted headshot state;
                // this bypasses HitConfirmed's debounce and proves that the
                // voice reservation itself rejects a weaker body tick.
                Check(choose(0, 1, 0, priority("hit_tick", true, 0f), false,
                        starts[0] + .01d) == -1 && keys[0] == "headshot_crack",
                    "Protected headshot voice rejects a body tick independently of hit cooldown");
                AarisAudioDirector.EmptyMagazine(Vector3.zero);
                int empty = Index(keys, "empty_magazine");
                Check(empty >= 3 && empty <= 5, "Dry fire uses equipment pool without stealing gun or headshot");
                double emptyStarted = starts[empty];
                for (int i = 0; i < 100; i++) AarisAudioDirector.EmptyMagazine(Vector3.zero);
                Check(starts[empty] == emptyStarted, "Held empty trigger is rate limited");
                AudioClip killCue = (AudioClip)Read(audio, "eliminationCue");
                Check(killCue != null && killCue.channels == 1 && killCue.frequency == 22050 &&
                    killCue.samples <= 2700, "Distinct short elimination cue is resident before the first kill");
                Reset(audio, voices, keys, until);
                AudioClip firstSpeech = clips.TryGetValue("first_kill", out AudioClip firstValue) ? firstValue : null;
                clips["first_kill"] = null;
                AarisAudioDirector.PlayerElimination(true, Vector3.zero);
                int killVoice = Index(keys, "kill_confirm");
                Check(killVoice >= 3 && killVoice <= 5 && voices[killVoice].clip == killCue,
                    "Early kill confirms immediately even while optional announcer speech is absent");
                clips["first_kill"] = firstSpeech;
                int allSources = Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
                Reset(audio, voices, keys, until);
                AarisAudioDirector.GunShot("AR", "AssaultRifle", Vector3.right * 90f, false);
                int far = Index(keys, "ar_shot", 6);
                Check(far >= 6 && far < 14 && filters[far].enabled && filters[far].cutoffFrequency < 6000f,
                    "90m gunshot reuses one spatial voice and its precreated low-pass filter");
                Reset(audio, voices, keys, until);
                typeof(AarisAudioDirector).GetField("nextWorldVoice", Fields).SetValue(audio, far);
                AarisAudioDirector.GunShot("AR", "AssaultRifle", Vector3.right * 12f, false);
                Check(keys[far] == "ar_shot" && !filters[far].enabled && voices[far].priority < 110,
                    "A reused nearby shot clears distant filtering and restores tactical priority");
                Reset(audio, voices, keys, until);
                AarisAudioDirector.GunShot("AR", "AssaultRifle", Vector3.right * 150f, false);
                int approachCue = Index(keys, "ar_shot", 6);
                Check(approachCue >= 6 && approachCue < 14 && filters[approachCue].enabled &&
                    filters[approachCue].cutoffFrequency <= 1700f,
                    "Real approaching 150m gunfire remains a filtered bounded spatial cue");
                Reset(audio, voices, keys, until);
                AarisAudioDirector.GunShot("AR", "AssaultRifle", Vector3.right * 181f, false);
                Check(Index(keys, "ar_shot") == -1, "Gunfire beyond180m is dropped before a voice is assigned");
                play("step_dirt", Vector3.right * 10f, .5f, 1f, true);
                Check(Index(keys, "step_dirt") >= 14, "Nearby rival footsteps use reserved spatial channels");
                double now = AudioSettings.dspTime;
                for (int i = 6; i < 14; i++)
                { keys[i] = "ar_shot"; until[i] = now + 1d; starts[i] = now; priorities[i] = 180; }
                Check(choose(6, 8, 6, 95, false, now) == 6, "Nearby threat can replace the oldest distant shot deterministically");
                for (int i = 6; i < 14; i++) priorities[i] = 95;
                Check(choose(6, 8, 6, 180, false, now) == -1, "Distant volley cannot steal nearby gun voices");
                for (int i = 6; i < 14; i++) explosions[i] = true;
                Check(choose(6, 8, 6, 40, false, now) == -1, "Busy explosion bodies remain protected");
                Check(priority("step_dirt", false, 10f) < priority("ar_shot", false, 90f),
                    "Nearby enemy footfall priority exceeds distant gunfire");
                Check(gameplayRng == JsonUtility.ToJson(UnityEngine.Random.state),
                    "Gun and Foley variation preserve gameplay RNG");

                Reset(audio, voices, keys, until);
                enemy = new GameObject("Temporary enemy contact fixture");
                footstep(0, enemy.transform, Vector3.zero, true, 25f, Time.time);
                footstep(0, enemy.transform, Vector3.zero, true, 25f, Time.time + .5f);
                Check(Index(keys, "step_dirt") == -1 && Index(keys, "step_grass") == -1,
                    "Stationary rival contacts do not emit footfalls");
                footstep(1, enemy.transform, Vector3.zero, false, 25f, Time.time);
                Check(((Transform[])Read(audio, "rivalStepActors"))[1] == null,
                    "Airborne rival contacts cannot initialize walking sounds");

                // A real floor verifies the positive movement/support path.
                // Use three separate logical contacts in the same rendered
                // frame; the third is closer and would otherwise steal a
                // reserved source, so unchanged voices prove the admission cap.
                floor = new GameObject("Concrete floor audio QA");
                floor.transform.position = Vector3.down * .1f;
                floor.AddComponent<BoxCollider>().size = new Vector3(80f, .2f, 10f);
                Physics.SyncTransforms();
                Type surfaceResolver = typeof(AarisAudioDirector).Assembly.GetType(
                    "Aaris.MapReview.AarisCombatSurfaceResolver", true);
                var prewarmSurface = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>),
                    surfaceResolver.GetMethod("Prewarm", Methods));
                prewarmSurface(true);
                var concreteVariants = (AudioClip[])Read(audio, "concreteFoley");
                Array.Clear(concreteVariants, 0, concreteVariants.Length);
                var contacts = new Transform[3];
                var startingPoints = new[] { Vector3.right * 10f, Vector3.right * 34.2f, Vector3.right * 5f };
                float contactTime = Time.time;
                for (int i = 0; i < contacts.Length; i++)
                {
                    var contact = new GameObject("Temporary walking contact " + i);
                    contact.transform.SetParent(enemy.transform, false);
                    contacts[i] = contact.transform;
                    contacts[i].position = startingPoints[i];
                    footstep(i + 2, contacts[i], startingPoints[i], true,
                        startingPoints[i].sqrMagnitude, contactTime);
                }
                contacts[0].position = Vector3.right * 10.8f;
                footstep(2, contacts[0], contacts[0].position, true,
                    contacts[0].position.sqrMagnitude, contactTime + .3f);
                int walkingVoice = Index(keys, "step_road", 14);
                Check(walkingVoice >= 14 && voices[walkingVoice].spatialBlend == 1f &&
                    Mathf.Abs(voices[walkingVoice].transform.position.x - 10.8f) < .001f &&
                    Mathf.Abs(voices[walkingVoice].transform.position.y) < .001f,
                    "Supported walking crosses its stride and emits a spatial footfall at the real floor");
                contacts[1].position = Vector3.right * 35f;
                footstep(3, contacts[1], contacts[1].position, true, 35f * 35f, contactTime + .3f);
                Check(keys[14] == "step_road" && keys[15] == "step_road" &&
                    (Mathf.Abs(voices[14].transform.position.x - 35f) < .001f ||
                     Mathf.Abs(voices[15].transform.position.x - 35f) < .001f),
                    "A grounded footfall at exactly35m retains a spatial voice");
                Vector3 firstStepPosition = voices[14].transform.position;
                Vector3 secondStepPosition = voices[15].transform.position;
                contacts[2].position = Vector3.right * 5.8f;
                footstep(4, contacts[2], contacts[2].position, true,
                    contacts[2].position.sqrMagnitude, contactTime + .3f);
                Check((int)Read(audio, "rivalStepAdmissions") == 2 &&
                    voices[14].transform.position == firstStepPosition &&
                    voices[15].transform.position == secondStepPosition,
                    "A third closer walking contact cannot exceed two ground admissions in one rendered frame");
                contacts[1].position = Vector3.right * 35.01f;
                footstep(3, contacts[1], contacts[1].position, true,
                    contacts[1].position.sqrMagnitude, contactTime + .6f);
                Check(((Transform[])Read(audio, "rivalStepActors"))[3] == null &&
                    (int)Read(audio, "rivalStepAdmissions") == 2 &&
                    voices[14].transform.position == firstStepPosition &&
                    voices[15].transform.position == secondStepPosition,
                    "Walking beyond35m clears contact without probing or assigning another voice");
                Reset(audio, voices, keys, until);

                VerifyIndoorFootsteps(audio, footstep, voices, keys, until, prewarmSurface, surfaceResolver);

                // Warm all measured delegates before taking managed-byte counts.
                number(42); priority("ar_shot", false, 20f);
                play("ar_shot", Vector3.zero, .3f, 1f, false);
                voices[1].Stop(); voices[2].Stop();
                keys[1] = keys[2] = null; until[1] = until[2] = 0d;
                long before = GC.GetAllocatedBytesForCurrentThread();
                int accepted = 0;
                for (int i = 0; i < 256; i++)
                {
                    voices[1].Stop(); voices[2].Stop();
                    keys[1] = keys[2] = null; until[1] = until[2] = 0d;
                    play("ar_shot", Vector3.zero, .3f, 1f, false);
                    if (keys[1] == "ar_shot" || keys[2] == "ar_shot") accepted++;
                    priority("ar_shot", false, i % 120);
                    number(i % 1000);
                }
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                report.AppendLine("ACCEPTED_DISPATCHES=" + accepted);
                report.AppendLine("MANAGED_BYTES=" + bytes);
                Check(accepted == 256 && bytes == 0, "256 accepted pooled dispatches and cached numeric labels allocate zero managed bytes");
                Check(Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length == allSources,
                    "Repeated dispatch creates no AudioSource objects");
                Check(number(36) == "36" && number(288) == "288" && number(1001) == "999+",
                    "Split ammo counters preserve current magazine and reserve values");
                Check(errors == 0 && warnings == 0, "Native audio fixture reports zero errors and warnings");
                report.AppendLine("DEVICE_AUDIO_CLIPPING_LATENCY=not_measured");
                exit = 0;
            }
            catch (Exception exception) { report.AppendLine("FAIL " + exception); }
            finally
            {
                if (actor != null) Object.Destroy(actor);
                if (enemy != null) Object.Destroy(enemy);
                if (floor != null) Object.Destroy(floor);
                if (testClip != null) Object.Destroy(testClip);
                Time.timeScale = oldScale;
                Application.logMessageReceived -= Log;
                report.AppendLine("RESULT=" + (exit == 0 ? "PASS" : "FAIL"));
                File.WriteAllText(Path.Combine(Output, "report.txt"), report.ToString());
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
