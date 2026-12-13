#!/usr/bin/env python3
"""Exercise the production bounded diagnostics writer under blocked and failed I/O.

Compiles the actual pure-C# helper, including its locks and background pump.
No Unity runtime or Android filesystem behavior is simulated by a passing run.
Compiler output, actual file-rotation fixtures and every other artifact stay /tmp.
"""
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
    with tempfile.TemporaryDirectory(prefix="aaris-diagnostic-writer-", dir="/tmp") as directory:
        work = Path(directory)
        executable = work / "regressions.exe"
        subprocess.run(compiler + ["-nologo", "-langversion:latest", "-optimize+",
                       "-out:" + str(executable),
                       str(ROOT / "Assets/AarisWorld/Scripts/AarisDiagnosticWriter.cs"),
                       str(ROOT / "Tools/Validation/DiagnosticWriterTests.cs")],
                       check=True, timeout=60)
        subprocess.run([str(mono), str(executable), str(work)], check=True, timeout=60)


if __name__ == "__main__":
    main()
