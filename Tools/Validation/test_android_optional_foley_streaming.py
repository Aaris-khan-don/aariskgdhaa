#!/usr/bin/env python3
"""Source-level Android audio loading regression (not Android FPS proof)."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
SOURCE = (ROOT / "Assets/AarisWorld/Scripts/AarisAudioDirector.cs").read_text()


class AndroidAudioBootTest(unittest.TestCase):
    def test_drop_and_explosion_cues_are_ready_at_awake(self):
        awake = SOURCE.split("private void Awake()", 1)[1].split(
            "private void LoadOptionalFoleySynchronously()", 1
        )[0]
        self.assertIn('if (!IsImmediateStartupCue(key)) continue;', awake)
        self.assertIn('clips[key] = Resources.Load<AudioClip>("SFX/" + key);', awake)
        self.assertLess(awake.index('clips[key] = Resources.Load<AudioClip>'),
                        awake.index("StartCoroutine(LoadAndroidAudioAcrossFrames());"))
        self.assertIn("#if UNITY_ANDROID && !UNITY_EDITOR", awake)
        self.assertIn("LoadOptionalFoleySynchronously();", awake)
        immediate = SOURCE.split("private static bool IsImmediateStartupCue(", 1)[1].split(
            "private IEnumerator LoadAndroidAudioAcrossFrames()", 1
        )[0]
        for key in ("plane_engine_loop", "jump_whoosh", "wind_rush_loop",
                    "canopy_glide_loop", "parachute_open", "parachute_land", "grenade_boom",
                    "grenade_tick", "car_engine_loop", "vehicle_boom"):
            self.assertIn('key == "' + key + '"', immediate)
        self.assertEqual(immediate.count('key == "'), 10)

    def test_android_base_cues_are_serialized_off_first_frame(self):
        body = SOURCE.split("private IEnumerator LoadAndroidAudioAcrossFrames()", 1)[1].split(
            "// Only one optional audio request integrates per frame", 1
        )[0]
        self.assertIn("yield return null; // let URP render the native terrain first", body)
        self.assertIn("foreach (string key in Keys)", body)
        self.assertIn("if (IsImmediateStartupCue(key)) continue;", body)
        self.assertIn('Resources.LoadAsync<AudioClip>(\n                    "SFX/" + key)', body)
        self.assertIn("yield return request;", body)
        self.assertIn("clips[key] = request.asset as AudioClip;", body)
        self.assertIn("yield return null; // bound native audio integration per frame", body)
        self.assertLess(body.index("yield return request;"),
                        body.index("yield return LoadOptionalFoleyAcrossFrames();"))
        self.assertEqual(body.count("Resources.LoadAsync<AudioClip>"), 1)
        self.assertNotIn("Shader.WarmupAllShaders", body)

    def test_essential_audio_native_import_fence(self):
        essential = SOURCE.split("private IEnumerator LoadAndroidAudioAcrossFrames()", 1)[1].split(
            "// Only one optional audio request integrates per frame", 1
        )[0]
        self.assertIn("AarisMobileStreamingFrameGate.TrackEssentialAudioLoad(request);", essential)
        self.assertLess(
            essential.index("Resources.LoadAsync<AudioClip>"),
            essential.index("TrackEssentialAudioLoad(request);")
        )
        gate = (ROOT / "Assets/AarisWorld/Scripts/AarisMobileStreamingFrameGate.cs").read_text()
        self.assertIn("internal static void TrackEssentialAudioLoad(ResourceRequest request)", gate)
        self.assertIn("private static bool IsEssentialAudioImportBusy()", gate)
        self.assertIn("if (!essentialAudioLoadInFlight.isDone)", gate)
        self.assertIn("essentialAudioCompletionFrame = Time.frameCount;", gate)
        self.assertEqual(gate.count("bool essentialAudioBusy = IsEssentialAudioImportBusy();"), 2)
        self.assertIn("essentialAudioLoadInFlight = null;", gate)
        self.assertIn("essentialAudioCompletionFrame = -1;", gate)
        harness = (ROOT / "Tools/Validation/StreamingAdmissionTests.cs").read_text()
        self.assertIn("private static void EssentialAudioFence()", harness)
        # Verify the actual Android entry point, including the pressure
        # transition between the essential clip and additive scene tests.
        android = harness.split("public static void Main()", 1)[1].split("#else", 1)[0]
        self.assertRegex(android, r"ImportFence\(\);\s+EssentialAudioFence\(\);\s+"
                                  r"MidLoadPressure\(\);\s+AdditiveSceneFence\(\);")

    def test_optional_loads_are_staggered_after_base(self):
        body = SOURCE.split("private IEnumerator LoadOptionalFoleyAcrossFrames()", 1)[1].split("#endif", 1)[0]
        self.assertEqual(body.count("yield return LoadOptionalFoleyAsset("), 5)
        self.assertIn("yield return null;", body)
        self.assertIn("for (int i = 0; i < grassFoley.Length; i++)", body)
        self.assertIn("for (int i = 0; i < punchFoley.Length; i++)", body)
        for path in ("footstep_grass_", "footstep_concrete_", "impactPunch_medium_",
                     "impactSoft_heavy_000", "impactMetal_light_000"):
            self.assertIn(path, body)

    def test_only_optional_variants_use_shared_gate(self):
        method = SOURCE.split("private IEnumerator LoadOptionalFoleyAsset(", 1)[1].split(
            "private IEnumerator LoadOptionalFoleyAcrossFrames()", 1)[0]
        self.assertIn("AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<AudioClip>(", method)
        self.assertIn("while (isActiveAndEnabled && request == null)", method)
        self.assertIn("if (request == null) yield return null;", method)
        self.assertLess(method.index("yield return request;"), method.index("AudioClip clip = request.asset as AudioClip;"))
        self.assertIn("if (!isActiveAndEnabled) yield break;", method)
        self.assertIn("yield return null;", method)
        self.assertIn("case FoleyGroup.Grass: grassFoley[index] = clip; break;", method)
        self.assertIn("case FoleyGroup.Concrete: concreteFoley[index] = clip; break;", method)
        self.assertIn("case FoleyGroup.Punch: punchFoley[index] = clip; break;", method)
        self.assertIn("case FoleyGroup.SoftLanding: softLandingFoley = clip; break;", method)
        self.assertIn("case FoleyGroup.MetalImpact: metalImpactFoley = clip; break;", method)
        self.assertNotIn("Resources.LoadAsync<AudioClip>", method)

    def test_gameplay_base_cues_remain_outside_optional_gate(self):
        essential = SOURCE.split("private IEnumerator LoadAndroidAudioAcrossFrames()", 1)[1].split(
            "private enum FoleyGroup", 1)[0]
        self.assertIn("ResourceRequest request = Resources.LoadAsync<AudioClip>(", essential)
        self.assertNotIn("TryStartOptionalLoadAsync", essential)
        self.assertIn("if (IsImmediateStartupCue(key)) continue;", essential)
        self.assertIn("clips[key] = request.asset as AudioClip;", essential)
        self.assertIn("yield return LoadOptionalFoleyAcrossFrames();", essential)
        gate = (ROOT / "Assets/AarisWorld/Scripts/AarisMobileStreamingFrameGate.cs").read_text()
        self.assertIn("if (IsAssetCleanupPending())", gate)
        self.assertIn("if (!optionalLoadInFlight.isDone)", gate)
        self.assertIn("if (IsOptionalImportBusy()) return false;", gate)
        self.assertIn("request.priority = -1;", gate)

    def test_not_yet_loaded_variants_have_base_fallback(self):
        get_clip = SOURCE.split("private AudioClip GetClip(string name)", 1)[1].split(
            "private static bool IsLowPriorityCue", 1
        )[0]
        self.assertIn("if (selected != null) return selected;", get_clip)
        self.assertIn("return clips.TryGetValue(name, out AudioClip value) ? value : null;", get_clip)

    def test_bounded_prewarmed_voice_pool_preserves_resident_source_catalog(self):
        self.assertIn("private const int VoiceCount = 16;", SOURCE)
        self.assertIn("private const int LocalVoiceCount = 6;", SOURCE)
        self.assertIn("private const int WorldStepVoiceStart = 14;", SOURCE)
        self.assertIn("private const int WorldStepVoiceCount = 2;", SOURCE)
        self.assertIn("public static IReadOnlyList<string> RequiredCueKeys => Keys;", SOURCE)
        self.assertIn("source.playOnAwake = false;", SOURCE)
        awake = SOURCE.split("private void Awake()", 1)[1].split(
            "private void LoadOptionalFoleySynchronously()", 1)[0]
        self.assertIn("for (int i = 0; i < voices.Length; i++)", awake)
        self.assertIn("voices[i] = MakeSource(audioRoot.transform,", awake)
        self.assertIn("voiceFilters[i] = voices[i].gameObject.AddComponent<AudioLowPassFilter>();", awake)
        one_shot = SOURCE.split("private void OneShot(", 1)[1].split(
            "private void UpdateLocalHeadroom(", 1)[0]
        # Keep nearby footsteps out of the shared gun/explosion channels;
        # neither pool expansion nor clip loads belong to accepted dispatch.
        self.assertIn("start = footstep ? WorldStepVoiceStart : LocalVoiceCount;", one_shot)
        self.assertIn("count = footstep ? WorldStepVoiceCount : WorldStepVoiceStart - LocalVoiceCount;", one_shot)
        self.assertIn("AudioClip clip = GetClip(name);", one_shot)
        for allocation in ("MakeSource(", "AddComponent<", "Resources.Load", "new GameObject("):
            self.assertNotIn(allocation, one_shot)


if __name__ == "__main__":
    unittest.main(verbosity=2)
