#!/usr/bin/env python3
"""Test production governor sampling independently of optional report admission."""
import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

DEFAULT_ROOT = Path(__file__).resolve().parents[2]


def fixture_source(root, runtime, fixture, braced):
    source = runtime.read_text()
    methods = [
        'private static bool IsBudgetAndroidGpu()',
        'private static bool IsAdreno610(string gpu)',
        'internal static bool UseConstrainedGpuStreamingBudget()',
        'private static bool HasExactGpuModel(string description, string model)',
        'private static float EffectiveAndroidTargetFps(int requestedFps)',
        'private void TuneAndroidResolution(Sample sample)',
        'private void TuneAndroidUploadBudget(Sample snapshot)',
        'private void SampleMobileFrameTiming()',
        'private bool CanRecordPeriodicDiagnostics()',
        'private void OnApplicationPause(bool paused)',
    ]
    independent = 'private void SampleAndroidGovernors()' in source
    if independent:
        methods += ['private void PopulateFrameSummary(Sample sample)', 'private void SampleAndroidGovernors()']
    production = '\n'.join(signature+' {'+braced(source,signature)+'}' for signature in methods)
    record = braced(source,'private void Record(string reason)')
    if not independent:
        # Extract the exact old numeric expressions from the initializer. This
        # only puts old Record's numeric summary into a callable fixture shell.
        start=record.index('            float total = 0;')
        end=record.index('            var s = new Sample',start)
        summary=record[start:end]
        for name in ('averageFps','p75FrameMs','p95FrameMs','p99FrameMs','framesOver50Ms','frameSamples','maxFrameMs'):
            match=re.search(r'\b'+name+r'\s*=\s*',record[end:])
            assert match,name
            rest=record[end+match.end():]
            depth=0
            for i,c in enumerate(rest):
                if c in '([': depth+=1
                elif c in ')]': depth-=1
                elif c==',' and depth==0: break
            summary+='            sample.'+name+' = '+rest[:i]+';\n'
        production+='\nprivate void PopulateFrameSummary(Sample sample) {\n'+summary+'}\n'
    update=braced(source,'private void Update()')
    ring='            float dt = Time.unscaledDeltaTime;\n            if (dt > 0) {'+braced(update,'if (dt > 0)')+'}'
    tail=update[update.index('            if (Time.unscaledTime >= sampleAt && CanRecordPeriodicDiagnostics())'):]
    assert tail.count('SampleAndroidGovernors();') == int(independent)
    timing_start=record.index('            s.effectiveTargetFps = EffectiveAndroidTargetFps(s.targetFps);')
    timing_end=record.index('            if (reason == "sample")',timing_start)
    report=record[timing_start:timing_end]+'            if (reason == "sample") {'+braced(record,'if (reason == "sample")')+'}'
    fields=''
    init=''
    if independent:
        for name in ('governorSample','governorSampleAt','governorGpuTimeTotalMs'):
            match=re.search(r'^\s*private [^\n;]+\b'+name+r'\b[^;]*;',source,re.M)
            assert match,name
            fields+=match.group(0)+'\n'
        awake=braced(source,'private void Awake()')
        assert awake.count('governorSampleAt = sampleAt;')==1
        init='governorSampleAt = sampleAt;'
    replacements={
        '/* GOVERNOR_FIELDS */':fields,
        '/* GOVERNOR_INITIALIZATION */':init,
        '/* FRAME_RING_UPDATE */':ring,
        '/* PERIODIC_UPDATE_TAIL */':tail,
        '/* REPORT_TIMING_AND_POLICY */':report,
        '/* PRODUCTION_METHODS */':production,
    }
    text=fixture.read_text()
    for marker,value in replacements.items():
        assert text.count(marker)==1,marker
        text=text.replace(marker,value)
    return text


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--root',type=Path,default=DEFAULT_ROOT)
    parser.add_argument('--runtime',type=Path)
    parser.add_argument('--gate',type=Path)
    parser.add_argument('--fixture',type=Path,default=Path(__file__).with_name('GovernorSamplingTests.cs'))
    parser.add_argument('--emit',type=Path)
    args=parser.parse_args()
    root=args.root.resolve()
    sys.path.insert(0,str(root/'Tools/Validation'))
    from run_runtime_native_work_csharp import braced
    runtime=args.runtime or root/'Assets/AarisWorld/Scripts/AarisMobileRuntime.cs'
    gate=args.gate or root/'Assets/AarisWorld/Scripts/AarisMobileStreamingFrameGate.cs'
    source=fixture_source(root,runtime,args.fixture,braced)
    if args.emit:
        args.emit.write_text(source)
        return
    data=os.environ.get('AARIS_UNITY_EDITOR_DATA')
    if data:
        editor=Path(data)
        mono=editor/'MonoBleedingEdge/bin/mono'
        compiler=[str(mono),str(editor/'MonoBleedingEdge/lib/mono/4.5/csc.exe')]
    else:
        mono,mcs=shutil.which('mono'),shutil.which('mcs')
        if not mono or not mcs: raise SystemExit('Install mono-mcs or set AARIS_UNITY_EDITOR_DATA')
        compiler=[mcs]
    with tempfile.TemporaryDirectory(prefix='aaris-governor-sampling-',dir='/tmp') as directory:
        path=Path(directory)
        harness=path/'fixture.cs'; harness.write_text(source)
        executable=path/'governor.exe'
        subprocess.run(compiler+['-nologo','-langversion:latest','-optimize+','-nowarn:0649,0169,0414','-define:UNITY_ANDROID','-out:'+str(executable),str(gate),str(harness)],check=True,timeout=60)
        subprocess.run([str(mono),str(executable)],check=True,timeout=60)


if __name__=='__main__':
    main()
