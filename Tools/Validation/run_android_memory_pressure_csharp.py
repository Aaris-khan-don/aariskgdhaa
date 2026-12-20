#!/usr/bin/env python3
"""Exercise the actual Android sampler's bounded worker and visible failure paths."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
ROOT = Path(__file__).resolve().parents[2]

def main():
    editor_data = os.environ.get("AARIS_UNITY_EDITOR_DATA")
    if editor_data:
        editor = Path(editor_data)
        mono = editor / "MonoBleedingEdge/bin/mono"
        compiler = [str(mono), str(editor / "MonoBleedingEdge/lib/mono/4.5/csc.exe")]
    else:
        mono, mcs = shutil.which("mono"), shutil.which("mcs")
        if not mono or not mcs:
            raise SystemExit("Install mono-mcs or set AARIS_UNITY_EDITOR_DATA")
        compiler = [mcs]
    with tempfile.TemporaryDirectory(prefix="aaris-memory-pressure-", dir="/tmp") as directory:
        executable = Path(directory) / "regressions.exe"
        subprocess.run(compiler + ["-nologo", "-langversion:latest", "-optimize+",
                       "-define:UNITY_ANDROID", "-out:" + str(executable),
                       str(ROOT / "Assets/AarisWorld/Scripts/AarisAndroidWorker.cs"),
                       str(ROOT / "Assets/AarisWorld/Scripts/AarisAndroidMemoryPressure.cs"),
                       str(ROOT / "Tools/Validation/AndroidMemoryPressureTests.cs")],
                       check=True, timeout=60)
        subprocess.run([str(mono), str(executable)], check=True, timeout=60)
if __name__ == "__main__":
    main()
