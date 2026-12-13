#!/usr/bin/env python3
"""Compare source-extracted wheel resolution/facing/grounding to main 2f6abe80.

The frozen original helper bodies are symbol-renamed only. Managed hierarchy
stubs measure traversal counts, allocation and transform equivalence; this is
not a native Unity/PhysX/Adreno performance result.
"""
import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile

from run_runtime_native_work_csharp import braced

ROOT = Path(__file__).resolve().parents[2]
WORLD = ROOT / 'Assets/AarisWorld/Scripts/AarisVehicleWorld.cs'
FIXTURE = ROOT / 'Tools/Validation/AuthoredWheelNameBufferTests.cs'


def fixture_source():
    source = WORLD.read_text(encoding='utf8')
    template = FIXTURE.read_text(encoding='utf8')
    def method(signature):
        assert source.count(signature) == 1, signature
        return signature + '\n        {' + braced(source, signature) + '}'
    blocks = {
        '/* PRODUCTION_WHEEL_VALUE */': method('internal readonly struct AarisResolvedVehicleWheels'),
        '/* PRODUCTION_WHEEL_RESOLVER */': method(
            'internal static AarisResolvedVehicleWheels ResolveEmbeddedWheels(Transform root)'),
        '/* PRODUCTION_FACE_AND_GROUND */': '\n'.join(method(signature) for signature in (
            'private static void FaceEmbeddedVehicleForward(Transform chassis,\n            Transform model, AarisResolvedVehicleWheels wheels)',
            'private static bool AlignEmbeddedTyresToRoad(Transform chassis,\n            Transform model, AarisResolvedVehicleWheels wheels)')),
    }
    for marker, block in blocks.items():
        assert template.count(marker) == 1, marker
        template = template.replace(marker, block)
    return template


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--emit', type=Path)
    args = parser.parse_args()
    source = fixture_source()
    if args.emit:
        args.emit.write_text(source, encoding='utf8')
        return
    mono, mcs = shutil.which('mono'), shutil.which('mcs')
    if not mono or not mcs:
        raise SystemExit('Mono and mcs are required')
    with tempfile.TemporaryDirectory(prefix='aaris-wheel-name-') as td:
        path, exe = Path(td)/'name.cs', Path(td)/'name.exe'
        path.write_text(source, encoding='utf8')
        subprocess.run([mcs, '-nologo','-langversion:latest',
                        '-optimize+', '-out:'+str(exe),str(path)],check=True,timeout=60)
        subprocess.run([mono,str(exe)],check=True,timeout=30)


if __name__ == '__main__':
    main()
