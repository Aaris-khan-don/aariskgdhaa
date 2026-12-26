#!/usr/bin/env python3
"""Compile actual probe/refinement bodies in bounded Unity stubs.

The cover provider deliberately models a union of axis-aligned world boxes;
it is not the production transformed-box geometry implementation. This tests
probe dispatch, filtering and deterministic authored-bound comparisons, not
Unity PhysX, native timings or Android FPS. Outputs are temporary only.
"""
import argparse
import re
from pathlib import Path
import shutil
import subprocess
import tempfile

from run_runtime_native_work_csharp import braced

ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / "Assets/AarisWorld/Scripts/AarisNearbyColliders.cs"
ARCHITECTURE = ROOT / "Assets/AarisWorld/Scripts/AarisNearbyColliders.Architecture.cs"
FIXTURE = ROOT / "Tools/Validation/BoundedColliderProbeTests.cs"


def fixture_source():
    code = SOURCE.read_text(encoding="utf-8")
    tests = FIXTURE.read_text(encoding="utf-8")
    match = re.search(r"private const int MaxCellsPerProbe = (\d+);", code)
    if not match:
        raise ValueError("missing bounded probe budget")
    body = braced(code, "internal bool HasPotentialInactiveObstacle(")
    movement = ARCHITECTURE.read_text(encoding="utf-8")
    architecture = braced(movement,
                          "private bool ArchitecturalBoundsBlocked(int index, Bounds probe)")
    director = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text(encoding="utf-8")
    sweep = braced(director, "internal bool WouldCrossInactiveCover(")
    methods = []
    for anchor in ("internal bool ProbeArchitecturalGeometryAlong(",
                   "private int CollectArchitecturalMovementCandidates(",
                   "private void AddArchitecturalMovementCandidate("):
        signature = movement[movement.index(anchor):].split("{", 1)[0]
        methods.append(signature + "{" + braced(movement, anchor) + "}")
    # Stop where the visible / architectural substep path begins.
    hidden = braced(director, "private bool ResolveVirtualSupportedMove(")
    hidden = hidden[:hidden.index("int steps =")]
    # Keep grid traversal and dispatch real. The fixture supplies known
    # intersection distances instead of invoking Unity's native narrow phase.
    rays = code[code.index("internal bool TryGetInactiveCoverHit("):
                code.index("private void ProbeStreamedCover(")]
    finite = braced(code, "private static bool Finite(Vector3 value)")
    for marker in ("/* RAY_METHODS */", "/* PROBE_BODY */", "/* FINITE_BODY */", "/* PROBE_CAP */",
                   "/* SWEEP_BODY */", "/* ARCHITECTURAL_BOUNDS_BODY */",
                   "/* MOVEMENT_METHODS */", "/* HIDDEN_BODY */"):
        if tests.count(marker) != 1:
            raise ValueError(f"fixture marker mismatch: {marker}")
    return (tests.replace("/* PROBE_BODY */", body)
                 .replace("/* RAY_METHODS */", rays)
            .replace("/* SWEEP_BODY */", sweep)
                 .replace("/* MOVEMENT_METHODS */", "\n".join(methods))
                 .replace("/* HIDDEN_BODY */", hidden)
                 .replace("/* ARCHITECTURAL_BOUNDS_BODY */", architecture)
                 .replace("/* FINITE_BODY */", finite)
                 .replace("/* PROBE_CAP */", match.group(1)))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--emit", type=Path)
    args = parser.parse_args()
    source = fixture_source()
    if args.emit:
        args.emit.write_text(source, encoding="utf-8")
        return
    mono = shutil.which("mono")
    mcs = shutil.which("mcs")
    if not mono or not mcs:
        raise SystemExit("Mono/mcs required to test the production C# method")
    with tempfile.TemporaryDirectory(prefix="aaris-bounded-probe-") as td:
        code = Path(td) / "probe.cs"
        exe = Path(td) / "probe.exe"
        code.write_text(source, encoding="utf-8")
        subprocess.run([mcs, "-nologo", "-langversion:latest", "-optimize+",
                        "-out:" + str(exe), str(code)],
                       check=True, timeout=60)
        subprocess.run([mono, str(exe)], check=True, timeout=20)


if __name__ == "__main__":
    main()
