#!/usr/bin/env python3
"""Exercise production audio/mixer methods in controlled fixtures, without Unity."""
import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from run_runtime_native_work_csharp import braced

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / 'Assets/AarisWorld/Scripts'


def fixture_source():
    audio = (SRC / 'AarisAudioDirector.cs').read_text()
    rival = (SRC / 'AarisOfflineBRDirector.cs').read_text()
    presentation = (SRC / 'AarisOfflineRival.Presentation.cs').read_text()
    drop = braced(audio, 'private void TickDrop(')
    engine = braced(audio, 'private void TickVehicle(')
    forest = braced(audio, 'private void TickForestAmbience(')
    check = 'if (!paused && Time.unscaledTime >= nextForestVoiceCheck)'
    # Every real active phase must clear its retired-silence state, even when
    # the same clip/source is reused. These are exact production statements.
    drop_reset = re.findall(r'^            dropLoopsSettled = false;$', drop, re.M)
    engine_reset = re.findall(r'^            engineLoopSettled = false;$', engine, re.M)
    assert len(drop_reset) == len(engine_reset) == 1
    assert drop.index(drop_reset[0]) > drop.index('if (!activeDrop)')
    assert engine.index(engine_reset[0]) > engine.index('if (car == null)')
    # A rebuilt rig now initializes the mixer from its current travel speed.
    # Check both initialization and the per-tick handoff to the real mixer.
    sync = braced(rival, 'private void SynchronizeAnimationPose(')
    assert sync.index('visualBlend = Mathf.Clamp01(speed / 1.4f);') < sync.index('ApplyRivalGait(speed, 0f, true);')
    assert sync.index('ApplyRivalGait(speed, 0f, true);') < sync.index('graph.Evaluate(0f);')
    assert 'ApplyRivalGait(rivalActualSpeed, dt, false);' in braced(presentation, 'private void TickRivalLocomotion(')
    assert 'graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);' in rival
    assert 'UpdateAnimationBlend(wanted, dt);' in rival
    template = (ROOT / 'Tools/Validation/IdleAudioAnimationTests.cs').read_text()
    local_mix = audio.index('private void UpdateLocalHeadroom(')
    dispatch = braced(audio, 'private void OneShot(')
    dispatch = dispatch[dispatch.index('voiceGains[selected] = gain;'):]
    items = {
        '/* LOCAL_MIX */': re.search(r'private const float LocalMixCeiling = [^;]+;', audio).group() +
            '\n' + audio[local_mix:audio.index('{', local_mix) + 1] +
            braced(audio, 'private void UpdateLocalHeadroom(') + '}',
        '/* LOCAL_START */': braced(dispatch, 'if (local)'),
        '/* WORLD_MIX */': '\n'.join(re.findall(
            r'private const (?:int|float) (?:VoiceCount|LocalVoiceCount|WorldStepVoiceStart|WorldMixCeiling) = [^;]+;',
            audio)) + '\n' + audio[audio.index('private bool GrenadeVoice('):
                                    audio.index('{', audio.index('private void UpdateWorldHeadroom(')) + 1] +
            braced(audio, 'private void UpdateWorldHeadroom(') + '}',
        '/* VOICE_BUSY */': 'private bool VoiceBusy(int index, double now) {' +
            braced(audio, 'private bool VoiceBusy(') + '}',
        '/* SELECT_VOICE */': 'private int SelectVoice(int start, int count, int cursor, int priority, ' +
            'bool incidental, double now) {' + braced(audio, 'private int SelectVoice(') + '}',
        '/* FOREST_BED */': 'internal float SampleForestBed(AarisLandscapeWind wind, Vector3 ear, out Vector3 tree) {' +
            braced(audio, 'private float SampleForestBed(') + '}',
        '/* FOREST_VOLUME */': 'private static void SetForestVolume(AudioSource source, ref float volume, ' +
            'ref bool playing, float target, float dt) {' + braced(audio, 'private static void SetForestVolume(') + '}',
        '/* FOREST_VOICE_CHECK */': check + ' {' + braced(forest, check) + '}',
        '/* ANIMATION_METHOD */': 'private void UpdateAnimationBlend(float wanted, float dt) {' +
            braced(rival, 'private void UpdateAnimationBlend(') + '}',
        '/* GAIT_METHOD */': 'private void ApplyRivalGait(float speed, float dt, bool snap) {' +
            braced(presentation, 'private void ApplyRivalGait(') + '}',
        '/* ADJUST_METHOD */': 'private static bool AdjustLoop(AudioSource source, float volume, float pitch, float dt) {' +
            braced(audio, 'private static bool AdjustLoop(') + '}',
        '/* BEGIN_METHOD */': 'private static void BeginLoop(AudioSource source, AudioClip clip) {' +
            braced(audio, 'private static void BeginLoop(') + '}',
        '/* INACTIVE_DROP */': braced(drop, 'if (!activeDrop)'),
        '/* INACTIVE_ENGINE */': braced(engine, 'if (car == null)'),
        '/* DROP_INVALIDATION */': drop_reset[0],
        '/* ENGINE_INVALIDATION */': engine_reset[0],
    }
    for marker, body in items.items():
        assert template.count(marker) == 1
        template = template.replace(marker, body)
    return template


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--emit', type=Path)
    args = parser.parse_args()
    source = fixture_source()
    if args.emit:
        args.emit.write_text(source)
        return
    editor_data = os.environ.get('AARIS_UNITY_EDITOR_DATA')
    if editor_data:
        editor = Path(editor_data)
        mono = editor / 'MonoBleedingEdge/bin/mono'
        compiler = [str(mono), str(editor / 'MonoBleedingEdge/lib/mono/4.5/csc.exe')]
    else:
        mono, mcs = shutil.which('mono'), shutil.which('mcs')
        if not mono or not mcs:
            raise SystemExit('Install mono-mcs or set AARIS_UNITY_EDITOR_DATA')
        compiler = [mcs]
    with tempfile.TemporaryDirectory(prefix='aaris-idle-audio-animation-unit-') as directory:
        path = Path(directory)
        (path / 'fixture.cs').write_text(source)
        executable = path / 'fixture.exe'
        subprocess.run(compiler + ['-nologo', '-langversion:latest', '-optimize+',
                       '-out:' + str(executable), str(path / 'fixture.cs')],check=True,timeout=60)
        subprocess.run([str(mono),str(executable)],check=True,timeout=60)


if __name__ == '__main__':
    main()
