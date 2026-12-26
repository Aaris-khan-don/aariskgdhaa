#!/usr/bin/env python3
"""Execute production diagnostics guards with counted native API stand-ins.

Runs the actual source condition/helper, not a parallel Python implementation.
Native counter existence/units are separately verified by
AarisMobileDiagnosticsQA.Verify in the real Unity Editor.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from run_runtime_native_work_csharp import braced

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "Assets/AarisWorld/Scripts"


def fixture_source():
    runtime = (SCRIPTS / "AarisMobileRuntime.cs").read_text()
    start = runtime.index("if (", runtime.index(
        "// SceneManager.UnloadSceneAsync destroys scene objects"))
    header = runtime[start:runtime.index("{", start)]
    memory_guard = header + "{" + braced(runtime[start:], "if (") + "}"
    overlay = (SCRIPTS / "AarisMobilePerfOverlay.cs").read_text()
    signature = "internal static long ReadGcAllocatedBytes(ProfilerRecorder recorder)"
    reader = signature + "{" + braced(overlay, signature) + "}"
    interval = runtime[runtime.index("private struct IntervalStats"):
                       runtime.index("#if UNITY_ANDROID", runtime.index("private sealed class FrameInterval"))]
    # The serialized layout must survive both Editor and Android compilation.
    sample = braced(runtime, "private sealed class Sample")
    assert "public IntervalStats interval" in sample and "#if" not in sample
    assert "frameInterval.Add(dt);" in braced(runtime, "private void Update()")
    assert "frameInterval.Reset(" in braced(runtime, "private void OnApplicationPause(")
    assert "frameInterval.Finish(" in braced(runtime, "private void Record(string reason)")
    budget = (SCRIPTS / "AarisMobileWorldBudget.cs").read_text()
    gate = (SCRIPTS / "AarisMobileStreamingFrameGate.cs").read_text()
    late = "internal static float LateInterval(float budget, float refresh, float fraction = .42f)"
    tuning = runtime[runtime.index("private void TuneAndroidResolution("):]
    tuning = tuning[:tuning.index("#endif")]
    world_frame = "\n".join(signature + "{" + braced(runtime, signature) + "}"
                            for signature in (
                                "private void OnApplicationFocus(bool focused)",
                                "private void OnApplicationPause(bool paused)",
                                "private void ObserveWorldFrame(float dt)",
                                "private void UpdateGroundView()",
                                "private int PreferredFoliageTile(Camera camera, int desired)",
                                "private void LateUpdate()",
                                "internal static int ScopedVegetationTier(float zoom, float verticalFov, float aspect,\n            int currentTier)",
                                "internal static float ScopedVegetationDistance(float wideView, float authored, int tier)",
                            ))
    recovery_signature = "private bool TryClaimWorldBudgetWork(bool due)"
    recovery = recovery_signature + "{" + braced(runtime, recovery_signature) + "}"
    world_frame += "\n" + recovery
    timing = "private void SampleMobileFrameTiming(){" + braced(runtime, "private void SampleMobileFrameTiming()") + "}"
    # Compile the Android branch of the real keyboard/touch handler here.
    controls = braced(overlay, "private void HandleControls()")
    # Let the compiler select the production path. A moved or missing
    # guard must fail fixture generation instead of silently testing desktop.
    directives = [line.strip() for line in controls.splitlines() if line.lstrip().startswith("#")]
    if directives != ["#if UNITY_ANDROID && !UNITY_EDITOR", "#endif"]:
        raise ValueError("Review the mobile HandleControls guard before compiling this fixture")
    fixture = (ROOT / "Tools/Validation/MobileDiagnosticsTests.cs").read_text()
    for marker, production in (("/* CONTROLS */", controls),
                               ("/* MEMORY_GUARD */", memory_guard),
                               ("/* LATE_INTERVAL */", late + "{" + braced(gate, late) + "}"),
                               ("/* INTERVAL */", interval),
                               ("/* WORLD_BUDGET */", braced(budget, "internal sealed class AarisMobileWorldBudget")),
                               ("/* WORLD_FRAME */", world_frame),
                               ("/* QUALITY_ADMISSION */", recovery),
                               ("/* FRAME_TIMING */", timing),
                               ("/* TUNING */", tuning),
                               ("/* BYTE_READER */", reader)):
        assert fixture.count(marker) == 1
        fixture = fixture.replace(marker, production)
    return "#define UNITY_ANDROID\n" + fixture


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--emit", type=Path)
    args = parser.parse_args()
    source = fixture_source()
    if args.emit:
        args.emit.write_text(source)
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
    with tempfile.TemporaryDirectory(prefix="aaris-mobile-diagnostics-", dir="/tmp") as directory:
        work = Path(directory)
        code = work / "fixture.cs"
        code.write_text(source)
        executable = work / "fixture.exe"
        subprocess.run(compiler + ["-nologo", "-langversion:latest", "-optimize+",
                       "-out:" + str(executable), str(code)], check=True, timeout=60)
        subprocess.run([str(mono), str(executable)], check=True, timeout=60)
        visuals = work / "visuals.exe"
        subprocess.run(compiler + ["-nologo", "-langversion:latest", "-optimize+",
                       "-out:" + str(visuals), str(SCRIPTS / "AarisAdreno610RenderSettings.cs"),
                       str(SCRIPTS / "AarisAlsCrouchBlend.cs"),
                       str(ROOT / "Tools/Validation/MobileVisualPolicyTests.cs")],
                       check=True, timeout=60)
        subprocess.run([str(mono), str(visuals)], check=True, timeout=60)


if __name__ == "__main__":
    main()
