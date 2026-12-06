#!/usr/bin/env python3
"""Exercise exact production Android logging scheduling on Unity's bundled Mono.

Usage: run_diagnostics_restart_queue_csharp.py [REPO] [--source CANDIDATE_CS]
All generated files stay under /tmp. --emit-only emits a fixture without tools.
"""
from __future__ import annotations

import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile


LITERALS = re.compile(
    r'//[^\n]*|/\*[\s\S]*?\*/|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'
    r"'(?:\\.|[^'\\])*'", re.MULTILINE
)


def braced(source: str, signature: str) -> str:
    if source.count(signature) != 1:
        raise ValueError(f"Expected one production signature: {signature}")
    clean = LITERALS.sub(lambda m: re.sub(r"[^\n]", " ", m.group(0)), source)
    start = clean.index("{", source.index(signature) + len(signature))
    depth = 1
    for end in range(start + 1, len(clean)):
        depth += (clean[end] == "{") - (clean[end] == "}")
        if depth == 0:
            return source[start + 1:end]
    raise ValueError(f"Unclosed production body: {signature}")


def fixture(source: str, template: str) -> str:
    awake = braced(source, "private void Awake()")
    start = awake.index("string initialPath = logPath;")
    initialize = awake[start:awake.index("#else", start)].strip()
    record = braced(source, "private void Record(string reason)")
    tail = record[record.index("if (logPath == null) return;"):].strip()
    signatures = [
        "private static string InitializeLogFile(string path)",
        "private static string AppendReport(string path, string report)",
    ]
    queue_fields = ""
    queue_signature = "private static Task<string> QueueLogWrite(Func<string> write)"
    if queue_signature in source:
        signatures.append(queue_signature)
        fields = []
        for pattern in (
            r"private static readonly object logWriteQueueLock\s*=\s*new object\(\);",
            r"private static Task logWriteQueueTail;",
        ):
            matches = re.findall(pattern, source)
            if len(matches) != 1:
                raise ValueError(f"Expected one actual queue field: {pattern}")
            fields.extend(matches)
        queue_fields = "\n".join(fields)
    methods = "\n".join(s + " {" + braced(source, s) + "}" for s in signatures)
    for marker, replacement in (
        ("/* QUEUE_FIELDS */", queue_fields),
        ("/* INITIALIZE_SCHEDULING */", initialize),
        ("/* RECORD_IO */", tail),
        ("/* PRODUCTION_METHODS */", methods),
    ):
        if template.count(marker) != 1:
            raise ValueError(f"Expected exactly one fixture marker: {marker}")
        template = template.replace(marker, replacement)
    return template


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("repository", type=Path, nargs="?",
        default=Path(__file__).resolve().parents[2])
    parser.add_argument("--source", type=Path)
    parser.add_argument("--emit-only", type=Path)
    args = parser.parse_args()
    root = args.repository.resolve()
    source_path = args.source or root / "Assets/AarisWorld/Scripts/AarisMobileRuntime.cs"
    template = Path(__file__).with_name("DiagnosticsRestartQueueTests.cs").read_text()
    contents = fixture(source_path.read_text(), template)
    if args.emit_only:
        target = args.emit_only.resolve()
        if not target.is_relative_to(Path("/tmp")):
            parser.error("Generated fixture must remain inside /tmp")
        target.write_text(contents)
        print(f"Emitted actual-source fixture: {target}")
        return 0
    editor_data = os.environ.get("AARIS_UNITY_EDITOR_DATA")
    if editor_data:
        editor = Path(editor_data)
        mono = editor / "MonoBleedingEdge/bin/mono"
        compiler = editor / "MonoBleedingEdge/lib/mono/4.5/csc.exe"
        if not mono.is_file() or not os.access(mono, os.X_OK) or not compiler.is_file():
            raise SystemExit("Configured Unity Mono/compiler unavailable: " + str(editor))
        compile_command = [str(mono), str(compiler)]
        runtime_command = [str(mono)]
        print("DIAGNOSTICS_QUEUE_COMPILER=Unity bundled Roslyn/Mono", flush=True)
    else:
        mono_path, mcs_path = shutil.which("mono"), shutil.which("mcs")
        if not mono_path or not mcs_path:
            raise SystemExit("C# validation unavailable: set AARIS_UNITY_EDITOR_DATA "
                "or install both mono and mcs. No validation was run.")
        compile_command = [mcs_path]
        runtime_command = [mono_path]
        print("DIAGNOSTICS_QUEUE_COMPILER=system mcs/mono", flush=True)
    with tempfile.TemporaryDirectory(prefix="aaris-diagnostics-queue-", dir="/tmp") as d:
        temporary = Path(d)
        harness, executable = temporary / "fixture.cs", temporary / "tests.exe"
        harness.write_text(contents)
        subprocess.run(compile_command + ["-nologo", "-langversion:latest",
            "-define:UNITY_ANDROID", "-optimize+", "-out:" + str(executable), str(harness)],
            check=True, timeout=60)
        return subprocess.run(runtime_command + [str(executable), str(temporary)], timeout=60).returncode


if __name__ == "__main__":
    raise SystemExit(main())
