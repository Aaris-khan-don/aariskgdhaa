from pathlib import Path
ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/AarisWorld/Scripts"
hud = (SRC / "AarisWeaponHUD.cs").read_text("utf-8")
visual = (SRC / "AarisCharacterVisual.cs").read_text("utf-8")
audio = (SRC / "AarisAudioDirector.cs").read_text("utf-8")

assert "if (canvas == null || !canvas.isActiveAndEnabled) return;" in hud
assert hud.index("slots[1] = CreateSlot(") < hud.index("RefreshControls();")
assert "if (canvas == null || (instance != null && instance != this)) return;" in hud

assert "!output.IsValid()" in visual
assert "index >= previous.Length || index >= output.GetInputCount()" in visual
assert "!layered.IsValid() || layered.GetInputCount() <= 1" in visual
assert "!playable.IsValid() || clip == null" in visual

# Null admission belongs to the shared selection policy, before either a free
# slot or a stolen slot can be returned to an audio caller.
busy = audio.split("private bool VoiceBusy(", 1)[1].split("private int SelectVoice(", 1)[0]
select = audio.split("private int SelectVoice(", 1)[1].split("private void OneShot(", 1)[0]
play = audio.split("private void OneShot(", 1)[1].split("private void UpdateLocalHeadroom(", 1)[0]
assert busy.index("if (voice == null) return false;") < busy.index("voice.isPlaying")
assert "voices[candidate] != null && !VoiceBusy(candidate, now)" in select
assert "if (voices[candidate] == null || explosionVoice[candidate]) continue;" in select
assert select.index("if (voices[candidate] == null") < select.index("selected = candidate;")
assert play.index("if (selected < 0) return;") < play.index("AudioSource voice = voices[selected];")
assert play.index("AudioSource voice = voices[selected];") < play.index("voice.isPlaying")

print("runtime reload guard regression checks passed")
