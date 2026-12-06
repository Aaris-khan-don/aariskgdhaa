#!/usr/bin/env python3
"""Production rival population/presentation admission under sustained GPU pressure."""
import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
sys.dont_write_bytecode=True

ROOT=Path(__file__).resolve().parents[2]


def fixture_source(root,br_path,vehicle_path,test_path,braced,base):
    source=br_path.read_text()
    assert base.count('public static void Main()')==1
    base=base.replace('public static void Main()','public static void ExistingStreamingSuiteMain()')
    assert base.count('public class GameObject : Object { }')==1
    base=base.replace('public class GameObject : Object { }','public class GameObject : Object { public bool activeSelf; public bool activeInHierarchy => activeSelf; }')
    assert base.count('public static float unscaledTime;')==1
    base=base.replace('public static float unscaledTime;','public static float unscaledTime, time, timeScale;')
    limits=''
    for name in ('RivalCount','MaximumSpawnPasses'):
        match=re.search(r'private const int '+name+r' = [^;]+;',source);assert match,name
        limits+=match.group(0)+'\n'
    far=re.search(r'internal const float FarVisualDistance = [^;]+;',source);assert far
    spawn_signature='if (!spawnComplete && Time.time >= nextSpawn &&\n                CanAttemptRivalSpawn())'
    assert source.count(spawn_signature)==1
    spawn=spawn_signature+' {'+braced(source,spawn_signature)+'}'
    rig_signature='if (!visualBuilt && playerDistanceSqr < 105f * 105f)'
    assert source.count(rig_signature)==1
    rig=rig_signature+' {'+braced(source,rig_signature)+'}'
    proxy_start=source.index('                bool farBand = cameraRelevant &&')
    proxy_signature='if (farBand && farVisualRoot == null)'
    proxy=source[proxy_start:source.index(proxy_signature,proxy_start)]+proxy_signature+' {'+braced(source,proxy_signature)+'}'
    admission='private bool CanAttemptRivalSpawn() {'+braced(source,'private bool CanAttemptRivalSpawn()')+'}'
    visible=re.search(r'internal bool HasVisibleBody =>[^;]+;',source);assert visible
    cadence='if (now >= nextVisualCheck && now >= staggeredVisualDelay)'
    assert source.count(cadence)==1
    cadence_open=cadence+' {\n                nextVisualCheck = now + .55f;'
    assert 'nextVisualCheck = now + .55f;' in braced(source,cadence)
    retry=re.search(r'if \(cameraRelevant && !HasVisibleBody\)\s*nextVisualCheck = now \+ 0.12f;',source);assert retry
    vehicle=vehicle_path.read_text()
    poll=re.search(r'if \(now < nextPoll\) return;\s*nextPoll = now \+ .3f;',vehicle);assert poll
    vehicle_claim='if (!AarisMobileStreamingFrameGate.TryClaimRequiredVehicleWork())'
    assert vehicle.count(vehicle_claim)==1
    vehicle_admission=vehicle_claim+' {'+braced(vehicle,vehicle_claim)+'}'
    text=test_path.read_text()
    for marker,value in {'/* RIVAL_LIMITS */':limits,'/* FAR_VISUAL_LIMIT */':far.group(0),'/* SPAWN_UPDATE */':spawn,
                        '/* SPAWN_ADMISSION */':admission,'/* RIG_PRESENTATION */':rig,'/* PROXY_PRESENTATION */':proxy,
                        '/* VISIBLE_BODY_PROPERTY */':visible.group(0),'/* PRESENTATION_CADENCE_OPEN */':cadence_open,
                        '/* PRESENTATION_RETRY */':retry.group(0),'/* VEHICLE_POLL_CADENCE */':poll.group(0),
                        '/* VEHICLE_REQUIRED_ADMISSION */':vehicle_admission}.items():
        assert text.count(marker)==1,marker
        text=text.replace(marker,value)
    return base+'\n'+text


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--root',type=Path,default=ROOT)
    parser.add_argument('--br',type=Path)
    parser.add_argument('--gate',type=Path)
    parser.add_argument('--vehicle',type=Path)
    parser.add_argument('--fixture',type=Path,default=Path(__file__).with_name('RivalAdmissionTests.cs'))
    parser.add_argument('--base-fixture',type=Path)
    parser.add_argument('--emit',type=Path)
    args=parser.parse_args();root=args.root.resolve()
    sys.path.insert(0,str(root/'Tools/Validation'))
    from run_runtime_native_work_csharp import braced
    if args.base_fixture:
        base=args.base_fixture.read_text()
    else:
        from run_streaming_admission_csharp import fixture_source as streaming_fixture
        base=streaming_fixture()
    br=args.br or root/'Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs'
    gate=args.gate or root/'Assets/AarisWorld/Scripts/AarisMobileStreamingFrameGate.cs'
    vehicle=args.vehicle or root/'Assets/AarisWorld/Scripts/AarisVehicleWorld.cs'
    source=fixture_source(root,br,vehicle,args.fixture,braced,base)
    if args.emit: args.emit.write_text(source);return
    editor_data=os.environ.get('AARIS_UNITY_EDITOR_DATA')
    if editor_data:
        editor=Path(editor_data);mono=editor/'MonoBleedingEdge/bin/mono'
        compiler=[str(mono),str(editor/'MonoBleedingEdge/lib/mono/4.5/csc.exe')]
    else:
        mono,mcs=shutil.which('mono'),shutil.which('mcs')
        if not mono or not mcs:raise SystemExit('Install mono-mcs or set AARIS_UNITY_EDITOR_DATA')
        compiler=[mcs]
    with tempfile.TemporaryDirectory(prefix='aaris-rival-admission-',dir='/tmp') as directory:
        path=Path(directory);harness=path/'fixture.cs';harness.write_text(source);executable=path/'rivals.exe'
        subprocess.run(compiler+['-nologo','-langversion:latest','-optimize+','-define:UNITY_ANDROID','-out:'+str(executable),str(gate),str(harness)],check=True,timeout=60)
        subprocess.run([str(mono),str(executable)],check=True,timeout=60)


if __name__=='__main__':main()
