#!/usr/bin/env python3
"""Compile exact production rival bootstrap and full gate against controlled Unity boundaries."""
from __future__ import annotations

import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

LITERALS = re.compile(
    r'//[^\n]*|/\*[\s\S]*?\*/|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'
    r"'(?:\\.|[^'\\])*'", re.MULTILINE)


def declaration(source: str, signature: str, field: bool = False) -> str:
    if source.count(signature) != 1:
        raise ValueError("Expected one production declaration: " + signature)
    clean = LITERALS.sub(lambda m: re.sub(r"[^\n]", " ", m.group(0)), source)
    start = source.index(signature)
    opener = clean.index("{", start + len(signature))
    depth = 1
    for end in range(opener + 1, len(clean)):
        depth += (clean[end] == "{") - (clean[end] == "}")
        if depth == 0:
            return source[start:clean.index(";", end) + 1 if field else end + 1]
    raise ValueError("Unclosed production declaration: " + signature)


def fixture(br: str, runtime: str) -> str:
    template = Path(__file__).with_name("RivalBootstrapTests.cs").read_text()
    signatures = [
        "private IEnumerator PrewarmRivalVisuals()",
        "private static bool IsUsableRivalClip(AnimationClip clip)",
        "private void ResolveRivalAvatar(string path)",
        "private static AnimationClip ResolveRivalClip(AnimationClip prewarmed, string primary, string fallback)",
        "private static AnimationClip LoadRivalClip(string path)",
        "private static void WarnMissingRivalPrefab()",
    ]
    optional = [
        "private bool IsRivalBootstrapRequired()",
        "private bool TryClaimRivalBootstrapWork()",
        "private ResourceRequest TryStartRivalBootstrapLoadAsync<T>(string path)",
    ]
    for signature in optional:
        if signature in br:
            signatures.append(signature)
    gpu = [
        "private static bool IsBudgetAndroidGpu()",
        "private static bool IsAdreno610(string gpu)",
        "internal static bool UseConstrainedGpuStreamingBudget()",
        "private static bool HasExactGpuModel(string description, string model)",
    ]
    replacements = {
        "/* GPU_POLICY */": "\n".join(declaration(runtime, x) for x in gpu),
        "/* PREFAB_PATHS */": declaration(br, "private static readonly string[] RivalVisualResourcePaths", True),
        "/* PRODUCTION_METHODS */": "\n".join(declaration(br, x) for x in signatures),
    }
    for marker, value in replacements.items():
        if template.count(marker) != 1:
            raise ValueError("Expected one fixture marker: " + marker)
        template = template.replace(marker, value)
    return template


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("repository", nargs="?", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--director", type=Path)
    parser.add_argument("--gate", type=Path)
    parser.add_argument("--runtime", type=Path)
    parser.add_argument("--emit", type=Path)
    args = parser.parse_args()
    src = args.repository.resolve() / "Assets/AarisWorld/Scripts"
    director = args.director or src / "AarisOfflineBRDirector.cs"
    gate = args.gate or src / "AarisMobileStreamingFrameGate.cs"
    runtime = args.runtime or src / "AarisMobileRuntime.cs"
    contents = fixture(director.read_text(), runtime.read_text())
    for label, path in (("DIRECTOR", director), ("GATE", gate), ("RUNTIME", runtime)):
        print(label + "_SHA256=" + hashlib.sha256(path.read_bytes()).hexdigest(), flush=True)
    if args.emit:
        output = args.emit.resolve()
        if not output.is_relative_to(Path("/tmp")):
            parser.error("Generated fixture must remain under /tmp")
        output.write_text(contents)
        return 0
    editor_data = os.environ.get("AARIS_UNITY_EDITOR_DATA")
    if editor_data:
        editor = Path(editor_data)
        mono = editor / "MonoBleedingEdge/bin/mono"
        csc = editor / "MonoBleedingEdge/lib/mono/4.5/csc.exe"
        if not mono.is_file() or not os.access(mono, os.X_OK) or not csc.is_file():
            raise SystemExit("Configured Unity compiler unavailable")
        compiler, runtime_command = [str(mono), str(csc)], [str(mono)]
    else:
        mono, mcs = shutil.which("mono"), shutil.which("mcs")
        if not mono or not mcs:
            raise SystemExit("Install mono-mcs or set AARIS_UNITY_EDITOR_DATA; no C# validation ran")
        compiler, runtime_command = [mcs], [mono]
    with tempfile.TemporaryDirectory(prefix="aaris-rival-bootstrap-", dir="/tmp") as directory:
        folder = Path(directory)
        harness, gate_copy, executable = folder / "fixture.cs", folder / "gate.cs", folder / "tests.exe"
        harness.write_text(contents)
        gate_copy.write_text(gate.read_text())
        subprocess.run(compiler + ["-nologo", "-langversion:latest", "-optimize+", "-define:UNITY_ANDROID",
            "-out:" + str(executable), str(harness), str(gate_copy)], check=True, timeout=60)
        return subprocess.run(runtime_command + [str(executable)], timeout=60).returncode


if __name__ == "__main__":
    raise SystemExit(main())
