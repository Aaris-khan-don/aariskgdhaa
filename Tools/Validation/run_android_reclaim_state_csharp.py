#!/usr/bin/env python3
"""Compile and exercise the production Android unused-asset reclaim branches.

The real callback, completion, critical and proactive branches are extracted
from MobileRuntime, including their cooldown constants. Controlled Android
memory/Unity AsyncOperation stand-ins exercise ordering; this is not native
Android reclamation timing or a claim that an Editor soak executes these paths.
All generated sources, compiler outputs and artifacts remain under /tmp.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def source_block(source, marker):
    start = source.index(marker)
    opening = source.index("{", start)
    depth = 1
    for end in range(opening + 1, len(source)):
        depth += (source[end] == "{") - (source[end] == "}")
        if depth == 0:
            return source[start:end + 1]
    raise AssertionError("Unterminated production block: " + marker)


def fixture_source():
    source = (ROOT / "Assets/AarisWorld/Scripts/AarisMobileRuntime.cs").read_text()
    gate = (ROOT / "Assets/AarisWorld/Scripts/AarisMobileStreamingFrameGate.cs").read_text()
    fixture = (ROOT / "Tools/Validation/AndroidReclaimStateTests.cs").read_text()
    constants = "\n".join(line for line in source.splitlines() if
                          "private const float SceneRetirementCalmSeconds" in line or
                          "private const float ProactiveAssetCleanupCooldownSeconds" in line)
    assert constants.count("private const float") == 2
    state = []
    for declaration in (
        "private static float unloadAfter;",
        "private static bool lowMemoryPending;",
        "private static bool criticalAssetCleanupPending;",
        "private static bool lowMemoryReportPending;",
        "private static int lowMemoryReportObservedFrame = -1;",
        "private static float proactiveAssetCleanupAfter;",
    ):
        assert source.count(declaration) == 1
        state.append(declaration.replace("private static", "internal static", 1))
    notification = "bool receivedLowMemory = lowMemoryPending;"
    assert notification in source
    gate_start = gate.index("internal static bool UnusedAssetCleanupInProgress =>")
    gate_predicate = gate[gate_start:gate.index(";", gate_start) + 1]
    diagnostic_marker = "assetUnloadInProgress ="
    assert source.count(diagnostic_marker) == 1
    diagnostic_start = source.index(diagnostic_marker) + len(diagnostic_marker)
    diagnostic_predicate = source[diagnostic_start:source.index(",", diagnostic_start)].strip()
    for label, text in (
        ("PRODUCTION_CONSTANTS", constants),
        ("PRODUCTION_CRITICAL_STATE", "\n".join(state)),
        ("PRODUCTION_RESET", source_block(source, "private static void ResetCriticalAssetCleanupState()").replace(
            "private static", "internal static", 1)),
        ("PRODUCTION_CALLBACK", source_block(source, "private void OnLowMemory()").replace(
            "private void", "internal void", 1)),
        ("PRODUCTION_COMPLETION", source_block(source, "if (assetUnloadStartedRealtime >= 0f")),
        ("PRODUCTION_CRITICAL", notification + "\n" + source_block(source, "if (lowMemoryPending)") +
            "\n" + source_block(source, "if (criticalAssetCleanupPending)")),
        ("PRODUCTION_PRESSURE", source_block(source,
            "if (AarisMobileStreamingFrameGate.RetiredAdditiveSceneCount > 0 &&")),
        ("PRODUCTION_PROACTIVE", source_block(source, "if (proactiveAssetCleanupPending &&")),
        ("PRODUCTION_DIAGNOSTIC_GATE", source_block(source, "private bool CanRecordPeriodicDiagnostics()")),
        ("PRODUCTION_LOW_MEMORY_REPORT", source_block(source, "if (lowMemoryReportPending &&")),
        ("PRODUCTION_GLOBAL_CLEANUP_PREDICATE", gate_predicate),
        ("PRODUCTION_CLEANUP_DIAGNOSTIC_PREDICATE", diagnostic_predicate),
    ):
        marker = "/* " + label + " */"
        assert fixture.count(marker) == 1
        fixture = fixture.replace(marker, text)
    return fixture


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--emit", type=Path)
    args = parser.parse_args()
    fixture = fixture_source()
    if args.emit:
        output = args.emit.resolve()
        if not output.is_relative_to("/tmp"):
            raise SystemExit("Generated fixture must stay under /tmp")
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_text(fixture)
        return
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
    with tempfile.TemporaryDirectory(prefix="aaris-android-reclaim-", dir="/tmp") as directory:
        work = Path(directory)
        code = work / "regressions.cs"
        code.write_text(fixture)
        executable = work / "regressions.exe"
        subprocess.run(compiler + ["-nologo", "-langversion:latest", "-optimize+", "-define:UNITY_ANDROID",
                       "-out:" + str(executable), str(code)], check=True, timeout=60)
        subprocess.run([str(mono), str(executable)], check=True, timeout=60)


if __name__ == "__main__":
    main()
