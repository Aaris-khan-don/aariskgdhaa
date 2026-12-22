"""Run the production flight scheduler and jump integration against controlled APIs.

Pass --island with materialized TerrainData, UnityPy and numpy to sample the
four saved height fields. Native renderer, colliders and input require Unity.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

from run_runtime_native_work_csharp import braced

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/AarisWorld/Scripts"


def fixture():
    routes = (SRC / "AarisOfflineBRDirector.Flights.cs").read_text()
    director = (SRC / "AarisOfflineBRDirector.cs").read_text()
    match = (SRC / "AarisOfflineBRDirector.MatchPacing.cs").read_text()
    motor = (SRC / "AarisThirdPersonPlayer.cs").read_text()
    template = (ROOT / "Tools/Validation/RivalFlightsTests.cs").read_text()
    # Keep actual planning, obstacle decisions, roster handoff and counters.
    bodies = routes[routes.index("internal const int ContestantCapacity"):
                    routes.index("private IEnumerator PrewarmPassengerModels")]
    bodies += routes[routes.index("private void CollectFlightPoses("):
                     routes.index("private void DrawFlights(")]
    for source, signature in (
            (director, "private void TrySpawnSlot(int index)"),
            (match, "private static float HorizontalDistanceSquared(Vector3 a, Vector3 b)"),
            (motor, "internal static float ShortJumpCorrection(")):
        start = source.index(signature)
        bodies += source[start:source.index("{", start)] + "{" + braced(source, signature) + "}\n"
    for source, signature in ((director, "internal bool AllowRivalDuel =>"),
                              (match, "internal int CurrentPlacement =>")):
        start = source.index(signature)
        bodies += source[start:source.index(";", start) + 1] + "\n"
    return template.replace("/* PRODUCTION */", bodies)


def export_heightmaps(directory):
    import UnityPy
    import numpy as np
    for asset in (ROOT / "Assets/TerrainDemoScene_URP/Terrain/Data").glob("Terrain_*.asset"):
        x, z = re.search(r"Terrain_(\d)_(\d)_", asset.name).groups()
        env = UnityPy.load(str(asset))
        terrain = next(o.read_typetree() for o in env.objects if o.type.name == "TerrainData")
        heights = np.asarray(terrain["m_Heightmap"]["m_Heights"], dtype="<f4")
        assert heights.size == 2049 ** 2
        (heights * (800 / 32766) - 120).tofile(directory / f"terrain{x}{z}.dat")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--island", action="store_true")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as temp:
        out = Path(temp)
        if args.island:
            export_heightmaps(out)
        (out / "fixture.cs").write_text(fixture())
        subprocess.run(["mcs", "-langversion:latest", "-out:" + str(out / "test.exe"),
                        str(SRC / "AarisRivalFlight.cs"), str(out / "fixture.cs")], check=True)
        subprocess.run(["mono", "test.exe"] + (["island"] if args.island else []),
                       cwd=out, check=True)
