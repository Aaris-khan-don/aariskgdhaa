#!/usr/bin/env python3
"""Execute the production culling-box transform against independent corner geometry."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from run_rival_foot_probe_csharp import source_block

ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--emit', type=Path)
    args = parser.parse_args()
    source = (ROOT / 'Assets/AarisWorld/Scripts/AarisCharacterVisual.cs').read_text()
    fixture = (ROOT / 'Tools/Validation/RivalSkinBoundsTests.cs').read_text().replace(
        '/* PRODUCTION_TRANSFORM */', source_block(source, 'internal static Bounds TransformPoseBounds('))
    if args.emit:
        if not args.emit.resolve().is_relative_to('/tmp'):
            raise SystemExit('Generated fixture must be under /tmp')
        args.emit.write_text(fixture)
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
    with tempfile.TemporaryDirectory(prefix='aaris-rival-skin-bounds-', dir='/tmp') as directory:
        path = Path(directory)
        generated = path / 'fixture.cs'
        generated.write_text(fixture)
        executable = path / 'regressions.exe'
        subprocess.run(compiler + ['-nologo', '-langversion:latest', '-optimize+',
                                  '-out:' + str(executable), str(generated)], check=True, timeout=60)
        subprocess.run([str(mono), str(executable)], check=True, timeout=60)


if __name__ == '__main__':
    main()
