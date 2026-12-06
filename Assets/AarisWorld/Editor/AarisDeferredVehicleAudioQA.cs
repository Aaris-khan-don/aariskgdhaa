#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Real production TickVehicle and native AudioSources in an unsaved scene.
    // This proves delayed binding/lifecycle, not device audibility or DSP latency.
    [InitializeOnLoad]
    public static class AarisDeferredVehicleAudioQA
    {
        private const string Session = "AarisDeferredVehicleAudioQA";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static StringBuilder report;
        private static int errors;
        private delegate void VehicleTick(bool driving, float dt);
        private static string Output => Path.Combine(Path.GetTempPath(), "aaris-deferred-vehicle-audio-qa");

        static AarisDeferredVehicleAudioQA()
        {
            EditorApplication.update += Update;
            Application.logMessageReceived += Log;
        }

        // Omit -quit; the fixture owns asynchronous Play Mode entry and exit.
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty)
                    throw new InvalidOperationException("UNSAVED_SCENE");
            Directory.CreateDirectory(Output);
            File.WriteAllText(Path.Combine(Output, "report.txt"), "RUNNING=true\n");
            SessionState.SetInt(Session + "RuntimeErrors", 0);
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Tested", false);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Exit", 1);
        }

        private static void Update()
        {
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                int code = FinalizeReport();
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session, false);
                EditorApplication.Exit(code);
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

        private static int FinalizeReport()
        {
            int code = SessionState.GetInt(Session + "Exit", 1);
            try
            {
                string path = Path.Combine(Output, "report.txt");
                string saved = File.ReadAllText(path);
                if (!saved.Contains("PENDING_PLAY_MODE_EXIT=true"))
                    throw new InvalidOperationException("AUDIO_QA_TERMINAL_EVIDENCE_MISSING");
                int recordedErrors = SessionState.GetInt(Session + "RuntimeErrors", 0);
                if (recordedErrors > 0)
                {
                    if (code == 0) saved += "FAIL LATE_RUNTIME_ERROR_OBSERVED\n";
                    code = 1;
                }
                saved += "RUNTIME_ERRORS=" + recordedErrors + "\nRESULT=" + (code == 0 ? "PASS" : "FAIL") + "\n";
                File.WriteAllText(path, saved);
            }
            catch (Exception error)
            {
                Debug.LogError("AUDIO_QA_FINALIZATION_FAILED " + error.GetType().Name + ": " + error.Message);
                code = 1;
            }
            return code;
        }

        private static object Read(object value, string name) =>
            value.GetType().GetField(name, Private).GetValue(value);
        private static void Write(object value, string name, object field) =>
            value.GetType().GetField(name, Private).SetValue(value, field);
        private static void Check(bool valid, string name)
        {
            if (!valid) throw new InvalidOperationException(name);
            report.AppendLine("PASS " + name);
        }
        private static void Log(string message, string stack, LogType type)
        {
            if (!SessionState.GetBool(Session, false) && !SessionState.GetBool(Session + "Finish", false)) return;
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            errors = SessionState.GetInt(Session + "RuntimeErrors", 0) + 1;
            SessionState.SetInt(Session + "RuntimeErrors", errors);
        }

        private static bool FlyoverMetadataCleared(AarisAudioDirector audio, int slot)
        {
            return (int)Read(audio, "flyoverVoiceSlot") == -1 &&
                ((string[])Read(audio, "voiceKeys"))[slot] == null &&
                ((double[])Read(audio, "voiceUntil"))[slot] == 0d &&
                ((double[])Read(audio, "worldVoiceUntil"))[slot] == 0d &&
                ((float[])Read(audio, "voiceGains"))[slot] == 0f &&
                ((float[])Read(audio, "worldVoiceGains"))[slot] == 0f;
        }

        private static void CheckFlyoverTeardown(AarisAudioDirector audio,
            Dictionary<string, AudioClip> clips, AudioClip clip)
        {
            const BindingFlags hiddenStatic = BindingFlags.Static | BindingFlags.NonPublic;
            var flyover = (Action<Vector3>)Delegate.CreateDelegate(typeof(Action<Vector3>),
                typeof(AarisAudioDirector).GetMethod("AirdropFlyover", hiddenStatic));
            var stop = (Action)Delegate.CreateDelegate(typeof(Action),
                typeof(AarisAudioDirector).GetMethod("StopAirdropFlyover", hiddenStatic));
            clips["plane_engine_loop"] = clip;
            AudioSource[] voices = (AudioSource[])Read(audio, "voices");
            string[] keys = (string[])Read(audio, "voiceKeys");
            double[] until = (double[])Read(audio, "voiceUntil");
            double[] worldUntil = (double[])Read(audio, "worldVoiceUntil");
            float[] gains = (float[])Read(audio, "voiceGains");
            float[] worldGains = (float[])Read(audio, "worldVoiceGains");
            Vector3 point = audio.transform.position + Vector3.up * 10f;
            flyover(point);
            int slot = (int)Read(audio, "flyoverVoiceSlot");
            Check(slot >= 0 && slot < voices.Length && voices[slot] != null &&
                keys[slot] == "plane_engine_loop" && voices[slot].clip == clip,
                "flyover_binds_a_real_existing_pooled_source");
            stop();
            Check(FlyoverMetadataCleared(audio, slot) && !voices[slot].isPlaying,
                "live_flyover_stop_releases_owned_metadata");
            stop();
            Check(FlyoverMetadataCleared(audio, slot), "live_flyover_duplicate_stop_is_idempotent");

            // Another cue can own the same pool slot by reset time. Preserve
            // its metadata rather than treating it as the retired flyover.
            flyover(point);
            slot = (int)Read(audio, "flyoverVoiceSlot");
            Check(slot >= 0 && slot < voices.Length && voices[slot] != null,
                "flyover_reentry_reuses_a_live_pooled_source");
            keys[slot] = "grenade_boom";
            until[slot] = worldUntil[slot] = AudioSettings.dspTime + 5d;
            gains[slot] = worldGains[slot] = .25f;
            double otherDeadline = until[slot];
            stop();
            Check((int)Read(audio, "flyoverVoiceSlot") == -1 && keys[slot] == "grenade_boom" &&
                until[slot] == otherDeadline && worldUntil[slot] == otherDeadline &&
                gains[slot] == .25f && worldGains[slot] == .25f,
                "flyover_stop_preserves_another_cue_ownership");
            voices[slot].Stop(); keys[slot] = null;
            until[slot] = worldUntil[slot] = 0d;
            gains[slot] = worldGains[slot] = 0f;

            flyover(point);
            slot = (int)Read(audio, "flyoverVoiceSlot");
            Check(slot >= 0 && slot < voices.Length && voices[slot] != null &&
                keys[slot] == "plane_engine_loop", "flyover_teardown_has_an_owned_native_source");
            AudioSource retired = voices[slot];
            GameObject root = (GameObject)Read(audio, "audioRoot");
            // Actual native destruction produces Unity fake-null wrappers. This
            // reproduces pooled-root-before-tactical-owner scene teardown order.
            Object.DestroyImmediate(root);
            Check(!ReferenceEquals(retired, null) && retired == null && root == null,
                "native_source_destroyed_before_owner_keeps_managed_wrapper");
            report.AppendLine("CASE=stop_flyover_after_native_pool_destruction");
            stop();
            Check(FlyoverMetadataCleared(audio, slot),
                "destroyed_flyover_stop_still_releases_owned_metadata");
            stop();
            Check(FlyoverMetadataCleared(audio, slot),
                "destroyed_flyover_duplicate_stop_is_idempotent");
            audio.enabled = false;
            Check((int)Read(audio, "flyoverVoiceSlot") == -1,
                "disable_tolerates_already_destroyed_native_pool");
        }

        private static void Test()
        {
            report = new StringBuilder("Unity " + Application.unityVersion + "\nPLAY_MODE=true\n");
            errors = SessionState.GetInt(Session + "RuntimeErrors", 0);
            GameObject actor = null, carObject = null;
            AudioClip startClip = null, lateClip = null;
            float scale = Time.timeScale;
            bool paused = AudioListener.pause;
            int exit = 1;
            try
            {
                Time.timeScale = 1f;
                AudioListener.pause = false;
                actor = new GameObject("Temporary deferred vehicle audio QA actor");
                actor.AddComponent<AudioListener>();
                var session = actor.AddComponent<AarisVehicleSession>();
                carObject = new GameObject("Temporary audio-only car state");
                var car = carObject.AddComponent<AarisVehicleMotor>();
                var body = carObject.GetComponent<Rigidbody>();
                body.useGravity = false;
                Write(car, "body", body);
                Write(car, "topSpeed", 20f);
                Write(session, "car", car);
                var audio = actor.AddComponent<AarisAudioDirector>();
                var engine = (AudioSource)Read(audio, "engineLoop");
                var clips = (Dictionary<string, AudioClip>)Read(audio, "clips");
                var tick = (VehicleTick)Delegate.CreateDelegate(typeof(VehicleTick), audio,
                    typeof(AarisAudioDirector).GetMethod("TickVehicle", Private));
                startClip = AudioClip.Create("Temporary car start dispatch", 2205, 1, 22050, false);
                lateClip = AudioClip.Create("Temporary delayed car engine", 2205, 1, 22050, false);
                clips["car_start"] = startClip;
                clips.Remove("car_engine_loop");
                engine.Stop();
                engine.clip = null;
                int sourceCount = Object.FindObjectsByType<AudioSource>(
                    FindObjectsInactive.Include, FindObjectsSortMode.None).Length;

                tick(true, .016f);
                Check((bool)Read(audio, "wasDriving") && engine.clip == null,
                    "entry_succeeds_while_engine_clip_is_not_resident");
                int cursor = (int)Read(audio, "nextLocalVoice");
                for (int i = 0; i < 10; i++) tick(true, .016f);
                Check((int)Read(audio, "nextLocalVoice") == cursor,
                    "pending_engine_does_not_replay_car_start");

                // Complete the same resource handoff used by staged Android load.
                clips["car_engine_loop"] = lateClip;
                tick(true, .016f);
                Check(engine.clip == lateClip,
                    "late_engine_clip_binds_without_exit_or_reentry");
                Check((int)Read(audio, "nextLocalVoice") == cursor,
                    "late_binding_does_not_replay_car_start");
                clips["car_engine_loop"] = startClip;
                for (int i = 0; i < 10; i++) tick(true, .016f);
                Check(engine.clip == lateClip,
                    "settled_drive_does_not_rebind_or_restart_engine");

                tick(false, .016f);
                engine.Stop(); engine.clip = null;
                clips.Remove("car_engine_loop");
                tick(true, .016f);
                tick(false, .016f);
                clips["car_engine_loop"] = lateClip;
                tick(false, .016f);
                Check(engine.clip == null, "exit_before_load_does_not_start_engine_on_foot");
                tick(true, .016f);
                Check(engine.clip == lateClip, "resident_clip_binds_on_next_real_entry");

                audio.enabled = false;
                engine.clip = null;
                clips.Remove("car_engine_loop");
                audio.enabled = true;
                tick(true, .016f);
                clips["car_engine_loop"] = lateClip;
                tick(true, .016f);
                Check(engine.clip == lateClip, "disable_resume_rearms_delayed_binding");
                Check(Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include,
                    FindObjectsSortMode.None).Length == sourceCount,
                    "recovery_creates_no_audio_sources");
                CheckFlyoverTeardown(audio, clips, lateClip);
                Check(errors == 0, "native_fixture_reports_zero_runtime_errors");
                report.AppendLine("DEVICE_AUDIBILITY_DSP_LATENCY=not_measured");
                exit = 0;
            }
            catch (Exception error) { report.AppendLine("FAIL " + error); }
            finally
            {
                if (actor != null) Object.Destroy(actor);
                if (carObject != null) Object.Destroy(carObject);
                if (startClip != null) Object.Destroy(startClip);
                if (lateClip != null) Object.Destroy(lateClip);
                Time.timeScale = scale;
                AudioListener.pause = paused;
                // Keep the observer alive through deferred Destroy and domain
                // reload; only the post-Play-Mode finalizer emits a terminal result.
                report.AppendLine("PENDING_PLAY_MODE_EXIT=true");
                File.WriteAllText(Path.Combine(Output, "report.txt"), report.ToString());
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }
    }
}
#endif
