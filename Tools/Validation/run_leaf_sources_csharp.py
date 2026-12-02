#!/usr/bin/env python3
"""Compile/test the production source-index parser without Unity or an APK."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def main():
    editor_data = os.environ.get('AARIS_UNITY_EDITOR_DATA')
    if editor_data:
        editor = Path(editor_data)
        mono = editor / 'MonoBleedingEdge/bin/mono'
        compiler = [str(mono), str(editor / 'MonoBleedingEdge/lib/mono/4.5/csc.exe')]
    else:
        mono, csc = shutil.which('mono'), shutil.which('csc') or shutil.which('mcs')
        if not mono or not csc:
            raise SystemExit('Set AARIS_UNITY_EDITOR_DATA or use an existing Mono C# toolchain')
        compiler = [csc]
    with tempfile.TemporaryDirectory(prefix='aaris-leaf-source-test-', dir='/tmp') as temporary:
        executable = Path(temporary) / 'leaf-source-tests.exe'
        sources = [ROOT / 'Assets/AarisWorld/Scripts/AarisLeafSourceIndex.cs',
                   ROOT / 'Tools/Validation/LeafSourceUnityStubs.cs',
                   ROOT / 'Tools/Validation/LeafSourceIndexTests.cs']
        subprocess.run(compiler + ['-nologo', '-langversion:latest', '-optimize+', '-out:' + str(executable)] +
                       [str(path) for path in sources], check=True, timeout=60)
        subprocess.run([str(mono), str(executable)], check=True, timeout=30)


if __name__ == '__main__':
    main()
