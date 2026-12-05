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
    // Native behavior checks in an unsaved, empty Play Mode fixture. No source
    // scene, model, material or prefab is saved by this test.
    [InitializeOnLoad]
    public static class AarisSensoryCombatQA
    {
        private const string Session = "AarisSensoryCombatQA";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-sensory-combat-qa");
        private static StringBuilder report;
        private static bool runtimeError;
        private delegate bool PassbyGeometry(Vector3 from, Vector3 to, Vector3 ears,
            out Vector3 point, out float distanceSquared);

        static AarisSensoryCombatQA() { EditorApplication.update += Tick; }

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

        private static object Read(object target, string name) =>
            target.GetType().GetField(name, Private).GetValue(target);
        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, Private).SetValue(target, value);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Private).Invoke(target, args);
        private static void Check(bool pass, string label)
        {
            if (!pass) throw new InvalidOperationException(label);
            report.AppendLine("PASS " + label);
        }
        private static GameObject Child(GameObject root, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform, false);
            return child;
        }
        private static void StopVoices(AarisAudioDirector audio)
        {
            foreach (AudioSource source in (AudioSource[])Read(audio, "voices")) source.Stop();
            // Explicit fixture reset also releases the new first-DSP-block
            // reservations; production callbacks never bypass their holds.
            Array.Clear((string[])Read(audio, "voiceKeys"), 0, ((AudioSource[])Read(audio, "voices")).Length);
            Array.Clear((double[])Read(audio, "voiceUntil"), 0, ((AudioSource[])Read(audio, "voices")).Length);
            Array.Clear((double[])Read(audio, "worldVoiceUntil"), 0, ((AudioSource[])Read(audio, "voices")).Length);
        }
        private static void Log(string text, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                runtimeError = true;
        }

        private static void Test()
        {
            report = new StringBuilder("Unity " + Application.unityVersion + "\nPLAY_MODE=true\n");
            runtimeError = false;
            Application.logMessageReceived += Log;
            var root = new GameObject("Temporary sensory combat QA");
            AudioClip testClink = null;
            int exit = 1;
            float previousScale = Time.timeScale;
            try
            {
                Time.timeScale = 1f;
                var geometry = (PassbyGeometry)Delegate.CreateDelegate(typeof(PassbyGeometry),
                    typeof(AarisAudioDirector).GetMethod("TryGetBulletPassbyPoint", Static));
                Vector3 ears = Vector3.up * 1.68f, point;
                float distance;
                Check(geometry(ears + Vector3.left * 10f, ears + Vector3.right * 10f,
                    ears, out point, out distance) && distance == 0f && point == ears,
                    "Resolved segment crosses the avatar ear point");
                Check(!geometry(ears + new Vector3(-10f, 3f, 0f),
                    ears + new Vector3(10f, 3f, 0f), ears, out point, out distance),
                    "Distant path does not invent a near miss");
                Check(!geometry(ears + Vector3.left * 10f, ears + Vector3.left * 2f,
                    ears, out point, out distance), "Round stopped before listener remains silent");
                Check(!geometry(ears + Vector3.right * 2f, ears + Vector3.right * 10f,
                    ears, out point, out distance), "Round travelling away remains silent");
                Check(!geometry(ears + Vector3.left, ears + Vector3.right * 10f,
                    ears, out point, out distance), "Point-blank muzzle is not a passby");
                Check(!geometry(ears, ears, ears, out point, out distance) &&
                    !geometry(new Vector3(float.NaN, 0f, 0f), ears,
                        ears, out point, out distance) &&
                    !geometry(new Vector3(float.PositiveInfinity, 0f, 0f), ears,
                        ears, out point, out distance), "Degenerate and nonfinite paths are rejected");
                Check(geometry(ears + Vector3.left * 10f, ears, ears, out point, out distance),
                    "True hit endpoint near ears is eligible without extrapolation");
                long before = GC.GetAllocatedBytesForCurrentThread();
                int accepted = 0;
                for (int i = 0; i < 10000; i++)
                    if (geometry(ears + Vector3.left * 10f, ears + Vector3.right * 10f,
                        ears, out point, out distance)) accepted++;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(accepted == 10000 && allocated == 0,
                    "Warm finite-segment geometry allocates zero managed bytes over 10000 calls");

                var actor = Child(root, "Player");
                var capsule = actor.AddComponent<CharacterController>();
                capsule.height = 1.8f; capsule.center = Vector3.up * .9f;
                var listener = Child(root, "Audio listener");
                listener.transform.position = ears;
                listener.AddComponent<AudioListener>();
                var audio = actor.AddComponent<AarisAudioDirector>();
                var clip = (AudioClip)Read(audio, "bulletPassbyClip");
                Check(clip != null && clip.channels == 1 && clip.samples == 1984 &&
                    clip.frequency == 22050, "One bounded original mono cue is prewarmed");
                var samples = new float[clip.samples];
                clip.GetData(samples, 0);
                bool nonzero = false, finite = true;
                foreach (float sample in samples)
                {
                    nonzero |= Mathf.Abs(sample) > .001f;
                    finite &= !float.IsNaN(sample) && !float.IsInfinity(sample) && Mathf.Abs(sample) <= .8f;
                }
                Check(nonzero && finite && samples[0] == 0f && samples[samples.Length - 1] == 0f,
                    "Cue has finite audible data and click-free boundaries");
                string randomState = JsonUtility.ToJson(UnityEngine.Random.state);
                AudioClip duplicate = (AudioClip)typeof(AarisAudioDirector).GetMethod(
                    "CreateBulletPassbyClip", Static).Invoke(null, null);
                var repeated = new float[duplicate.samples]; duplicate.GetData(repeated, 0);
                bool deterministic = true;
                for (int i = 0; i < samples.Length; i++) deterministic &= samples[i] == repeated[i];
                Object.Destroy(duplicate);
                Check(deterministic && randomState == JsonUtility.ToJson(UnityEngine.Random.state),
                    "Procedural cue is deterministic and preserves gameplay RNG");
                capsule.height = 1f; capsule.center = Vector3.up * .5f;
                Check(Mathf.Abs(((Vector3)Call(audio, "BulletPassbyEarPoint")).y - .88f) < .0001f,
                    "Ear detector follows the actual crouched capsule");
                capsule.height = 1.8f; capsule.center = Vector3.up * .9f;
                var shooter = Child(root, "Rival");
                shooter.transform.position = Vector3.left * 8f;
                MethodInfo passby = typeof(AarisAudioDirector).GetMethod("BulletPassby", Static);
                object[] shot = { ears + Vector3.left * 10f, ears + Vector3.right * 10f, shooter.transform };
                passby.Invoke(null, shot);
                var voices = (AudioSource[])Read(audio, "voices");
                int worldFirst = (int)typeof(AarisAudioDirector).GetField("LocalVoiceCount", Static).GetRawConstantValue();
                int worldEnd = (int)typeof(AarisAudioDirector).GetField("WorldStepVoiceStart", Static).GetRawConstantValue();
                Check(voices[worldFirst].clip == clip && voices[worldFirst].spatialBlend == 1f &&
                    voices[worldFirst].transform.position == ears && (int)Read(audio, "nextLocalVoice") == 0,
                    "Near miss uses the true closest point and existing 3D world pool");
                int cursor = (int)Read(audio, "nextWorldVoice");
                for (int i = 0; i < 100; i++) passby.Invoke(null, shot);
                Check((int)Read(audio, "nextWorldVoice") == cursor,
                    "100 same-frame shot callbacks remain bounded by one cooldown");
                Set(audio, "lastBulletPassbyAt", -10f);
                Time.timeScale = 0f; passby.Invoke(null, shot); Time.timeScale = 1f;
                Check((float)Read(audio, "lastBulletPassbyAt") == -10f,
                    "Paused gameplay does not emit new near misses");
                shot[2] = actor.transform; passby.Invoke(null, shot); shot[2] = shooter.transform;
                Check((float)Read(audio, "lastBulletPassbyAt") == -10f,
                    "Player's own muzzle cannot trigger incoming feedback");
                var botEffects = Child(root, "Rival effects").AddComponent<AarisRivalGunfireVfx>();
                Call(botEffects, "Bind", actor.transform);
                shooter.transform.position = Vector3.left * 100f;
                shot[0] = ears + Vector3.left * 100f;
                passby.Invoke(null, shot);
                Call(botEffects, "Emit", shooter.transform, (Vector3)shot[1], false);
                Check((float)Read(audio, "lastBulletPassbyAt") == Time.time &&
                    (int)Read(botEffects, "nextSlot") == 1,
                    "Incoming physical tracer remains admitted inside 120m");

                // All native sources deliberately busy: incidental feedback
                // must preserve every important world voice and its cursor.
                StopVoices(audio);
                testClink = AudioClip.Create("QA contact cue", 2205, 1, 22050, false);
                ((Dictionary<string, AudioClip>)Read(audio, "clips"))["shell_drop"] = testClink;
                for (int i = worldFirst; i < worldEnd; i++)
                { voices[i].clip = testClink; voices[i].loop = true; voices[i].Play(); }
                bool worldPlaying = true;
                for (int i = worldFirst; i < worldEnd; i++) worldPlaying &= voices[i].isPlaying;
                if (worldPlaying)
                {
                    Set(audio, "lastBulletPassbyAt", -10f);
                    cursor = (int)Read(audio, "nextWorldVoice");
                    passby.Invoke(null, shot);
                    bool preserved = (int)Read(audio, "nextWorldVoice") == cursor;
                    for (int i = worldFirst; i < worldEnd; i++) preserved &= voices[i].clip == testClink;
                    Check(preserved, "Saturated world pool keeps important ongoing voices intact");
                }
                else report.AppendLine("NOT_MEASURED native audio playback unavailable; saturation audition not claimed");
                StopVoices(audio);
                foreach (AudioSource source in voices) source.loop = false;

                var floor = Child(root, "Probed floor"); floor.transform.position = Vector3.down * .1f;
                floor.AddComponent<BoxCollider>().size = new Vector3(40f, .2f, 40f);
                var gunObject = Child(root, "Gun"); gunObject.transform.position = Vector3.up * 1.4f;
                var gun = gunObject.AddComponent<AarisEquippedGun>();
                var spec = new AarisWeaponSpec { id = "qa", displayName = "QA", modelResource = "QA",
                    category = "AR", rpm = 600, magazineSize = 30, reserveAmmo = 90, pellets = 1,
                    damage = 20f, rangeMetres = 100f, spreadDegrees = 1f, recoilPitchDegrees = 1f,
                    reloadSeconds = 2f, adsFov = 40f, weight = 1f };
                gun.Configure(spec, 7u); Physics.SyncTransforms();
                Call(gun, "EjectCasingNow");
                Check((bool)Read(gun, "casingHasGround") && !(bool)Read(gun, "casingGroundContactPlayed"),
                    "Player ejection resets first-contact flag and probes real support");
                var primary = (Transform)Read(gun, "casingTransform");
                float ground = (float)Read(gun, "casingGroundY");
                primary.position = new Vector3(0f, ground - .05f, 0f);
                Set(gun, "casingVelocity", Vector3.down * 5f);
                StopVoices(audio); cursor = (int)Read(audio, "nextWorldVoice");
                Call(gun, "Update");
                Check((bool)Read(gun, "casingGroundContactPlayed") &&
                    (int)Read(audio, "nextWorldVoice") != cursor,
                    "Primary shell plays clink at its first supported mathematical contact");
                cursor = (int)Read(audio, "nextWorldVoice");
                primary.position = new Vector3(0f, ground - .05f, 0f);
                Set(gun, "casingVelocity", Vector3.down * 5f); Call(gun, "Update");
                Check((int)Read(audio, "nextWorldVoice") == cursor, "Repeated primary bounce has no duplicate clink");
                Call(gun, "EjectCasingNow");
                Array shells = (Array)Read(gun, "shellTrail"); object shell = shells.GetValue(0);
                Transform pose = (Transform)Read(shell, "pose");
                pose.position = new Vector3(0f, (float)Read(shell, "groundY") - .05f, 0f);
                Set(shell, "velocity", Vector3.down * 5f); shells.SetValue(shell, 0);
                StopVoices(audio); cursor = (int)Read(audio, "nextWorldVoice"); Call(gun, "Update");
                Check((bool)Read(shells.GetValue(0), "groundContactPlayed") &&
                    (int)Read(audio, "nextWorldVoice") != cursor,
                    "Independent player ring shell owns its contact cue");
                Call(gun, "EjectCasingNow"); shell = shells.GetValue(1);
                pose = (Transform)Read(shell, "pose");
                pose.position = new Vector3(0f, (float)Read(shell, "groundY") - .05f, 0f);
                Set(shell, "hasGround", false); Set(shell, "velocity", Vector3.down * 5f); shells.SetValue(shell, 1);
                cursor = (int)Read(audio, "nextWorldVoice"); Call(gun, "Update");
                Check((bool)Read(shells.GetValue(1), "groundContactPlayed") &&
                    (int)Read(audio, "nextWorldVoice") == cursor, "Fallback floor guess never invents clink audio");
                for (int i = 0; i < 8; i++) Call(gun, "EjectCasingNow");
                Check(!(bool)Read(gun, "casingGroundContactPlayed"), "Reused primary casing admits its new first contact");

                shooter.transform.position = Vector3.right * 5f;
                Call(botEffects, "Emit", shooter.transform, ears, false);
                var botCasingSlots = (Array)Read(botEffects, "casings");
                int recentCasingSlot = ((int)Read(botEffects, "nextCasingSlot") - 1) % botCasingSlots.Length;
                object botCasing = botCasingSlots.GetValue(recentCasingSlot);
                pose = (Transform)Read(botCasing, "pose");
                ground = (float)Read(botCasing, "groundY");
                Check((bool)Read(botCasing, "hasGround"), "Rival shell retains its real floor proof");
                pose.position = new Vector3(1f, ground - .05f, 0f);
                Set(botCasing, "velocity", Vector3.down * 5f);
                StopVoices(audio); cursor = (int)Read(audio, "nextWorldVoice"); Call(botEffects, "Update");
                Check((bool)Read(botCasing, "groundContactPlayed") &&
                    (int)Read(audio, "nextWorldVoice") != cursor, "Rival shell plays first contact through shared pool");
                cursor = (int)Read(audio, "nextWorldVoice");
                pose.position = new Vector3(1f, ground - .05f, 0f);
                Set(botCasing, "velocity", Vector3.down * 5f); Call(botEffects, "Update");
                Check((int)Read(audio, "nextWorldVoice") == cursor, "Rival bounce is deduplicated");
                for (int i = 0; i < 12; i++) Call(botEffects, "Emit", shooter.transform, ears, false);
                Check(!(bool)Read(botCasing, "groundContactPlayed"), "Reused rival casing resets its contact flag");
                var victim = Child(root, "Immediate callback heal victim");
                victim.transform.position = Vector3.right * 4f;
                var receiver = victim.AddComponent<BoxCollider>();
                var health = victim.AddComponent<AarisOfflineHealth>();
                bool healed = false;
                health.HealthChanged += current =>
                {
                    if (healed) return;
                    healed = true;
                    current.RestoreHealth(25f);
                };
                MethodInfo applyDamage = typeof(AarisEquippedGun).GetMethod("ApplyDamage", Static,
                    null, new[] { typeof(Collider), typeof(float), typeof(GameObject),
                        typeof(Vector3?), typeof(float) }, null);
                bool registered = (bool)applyDamage.Invoke(null,
                    new object[] { receiver, 25f, actor, null, 1.75f });
                Check(registered && healed && health.CurrentHealth == health.MaximumHealth,
                    "Accepted weapon hit keeps its marker even when a callback immediately heals HP");
                Check(!runtimeError, "No runtime errors during sensory behavior checks");
                exit = 0;
            }
            catch (Exception ex) { report.AppendLine("FAIL " + ex); }
            finally
            {
                Application.logMessageReceived -= Log;
                Time.timeScale = previousScale;
                report.AppendLine("RESULT=" + (exit == 0 ? "PASS" : "FAIL"));
                File.WriteAllText(Path.Combine(Output, "report.txt"), report.ToString());
                Object.Destroy(root);
                if (testClink != null) Object.Destroy(testClink);
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
