#!/usr/bin/env python3
"""Run the actual enemy-cue state machine with controlled sight providers.

These checks execute production C# bodies. The providers record native-query
admission and supply explicit obstruction results; they do not emulate PhysX,
render a UI, or establish handset FPS.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from run_runtime_native_work_csharp import braced

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/AarisWorld/Scripts"


def fixture_source():
    maps = (SRC / "AarisTacticalAwareness.Map.cs").read_text()
    enemy = (SRC / "AarisTacticalAwareness.Enemies.cs").read_text()
    director = (SRC / "AarisOfflineBRDirector.cs").read_text()
    tactical = (SRC / "AarisTacticalAwareness.cs").read_text()
    queue = (SRC / "AarisTacticalSoundQueue.cs").read_text()
    # Keep the actual interval and cache size tied to production. The fixture
    # substitutes only native observations and the final visual placement.
    assert "HudInterval = 1f / 12f" in tactical
    fields_start = enemy.index("private struct EnemySightSample")
    fields_end = enemy.index("private void BuildEnemyCues()", fields_start)
    methods = []
    for signature in (
        "private void HideEnemyCues()",
        "private void DrawEnemyCues(float heading)",
        "private bool VisibleShooter(",
        "private static bool HasShooterSight(",
    ):
        start = enemy.index(signature)
        opening = enemy.index("{", start)
        methods.append(enemy[start:opening] + "{\n" + braced(enemy, signature) + "\n}")
    director_methods = []
    for signature in (
        "internal bool TryGetEngagedRival(int slot, out Vector3 position)",
        "internal bool TryGetSeparateShooter(int sourceId, out AarisOfflineRival source)",
        "internal bool TryRivalCoverDistance(Ray ray, float distance, out float hitDistance)",
    ):
        director_methods.append(signature + "\n{" + braced(director, signature) + "\n}")
    template = (ROOT / "Tools/Validation/EnemyCueVisibilityTests.cs").read_text()
    for marker, value in {
        "/* VEHICLE_MARKERS */": braced(maps, "private void DrawVehicleMarkers("),
        "/* SOUND_QUEUE */": queue[queue.index("namespace Aaris.MapReview"):],
        "/* ENEMY_SIGHT_FIELDS */": enemy[fields_start:fields_end],
        "/* ENEMY_CUE_METHODS */": "\n".join(methods),
        "/* DIRECTOR_METHODS */": "\n".join(director_methods),
    }.items():
        assert template.count(marker) == 1, marker
        template = template.replace(marker, value)
    return template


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
    with tempfile.TemporaryDirectory(prefix="aaris-enemy-cue-unit-") as directory:
        path = Path(directory)
        (path / "fixture.cs").write_text(source)
        executable = path / "fixture.exe"
        subprocess.run(compiler + ["-nologo", "-langversion:latest", "-optimize+",
                       "-out:" + str(executable), str(path / "fixture.cs")],
                       check=True, timeout=60)
        subprocess.run([str(mono), str(executable)], check=True, timeout=60)


if __name__ == "__main__":
    main()
