#!/usr/bin/env python3
"""Source-level invariants for the lightweight native foliage upgrade.

This check is not a substitute for Unity compilation or screenshot comparison.
Run: python3 Tools/Validation/test_mobile_foliage_illusion_contract.py
"""
import json
import math
import re
import struct
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
FOLIAGE = ROOT / "Assets/TerrainDemoScene_URP/ShaderGraphs"
TREE = ROOT / "Assets/TerrainDemoScene_URP/Prefabs/Trees"
INTERACT_GUID = "2c102aa2b5584f61bc013ccbc09d85c7"


def check_graph():
    source = (FOLIAGE / "TerrainGrass.shadergraph").read_text()
    blocks = [json.loads(chunk) for chunk in re.split(r"\n\s*\n(?=\{)", source)]
    nodes = {b["m_ObjectId"]: b for b in blocks if "m_ObjectId" in b}
    root = blocks[0]
    interaction = [
        b for b in blocks
        if b.get("m_Type") == "UnityEditor.ShaderGraph.CustomFunctionNode"
        and b.get("m_FunctionName") == "AarisGrassInteraction"
    ]
    assert len(interaction) == 1
    assert interaction[0]["m_FunctionSource"] == INTERACT_GUID
    node_id = interaction[0]["m_ObjectId"]
    assert node_id in {p["m_Id"] for p in root["m_Nodes"]}
    edges = root["m_Edges"]
    assert all(e["m_InputSlot"]["m_Node"]["m_Id"] in nodes and
               e["m_OutputSlot"]["m_Node"]["m_Id"] in nodes for e in edges)
    assert any(e["m_InputSlot"]["m_Node"]["m_Id"] == node_id for e in edges)
    assert any(e["m_OutputSlot"]["m_Node"]["m_Id"] == node_id for e in edges)
    meta = (FOLIAGE / "CustomFunctions/AarisGrassInteraction.hlsl.meta").read_text()
    assert "guid: " + INTERACT_GUID in meta

    ground = next(b for b in blocks if b.get("m_FunctionName") == "AarisDetailGround")
    assert ground["m_FunctionSource"] == "42c69bce689ca1845a44cd416f3614ef"
    inputs = {e["m_InputSlot"]["m_SlotId"]: nodes[e["m_OutputSlot"]["m_Node"]["m_Id"]]["m_Name"]
              for e in edges if e["m_InputSlot"]["m_Node"]["m_Id"] == ground["m_ObjectId"]}
    assert inputs == {0: "Sample Texture 2D", 1: "TerrainColorMatch (Custom Interpolator)",
                      2: "BiasedFade (Custom Interpolator)",
                      5: "PerInstanceRandom (Custom Interpolator)", 6: "Property"}
    outputs = {nodes[e["m_InputSlot"]["m_Node"]["m_Id"]]["m_Name"]
               for e in edges if e["m_OutputSlot"]["m_Node"]["m_Id"] == ground["m_ObjectId"]}
    powers = [b for b in blocks if b.get("m_FunctionName") == "AarisDetailPositivePower"]
    assert len(powers) == 3
    for power in powers:
        assert power["m_FunctionSource"] == ground["m_FunctionSource"]
        slots = [nodes[s["m_Id"]] for s in power["m_Slots"]]
        assert len(slots) == 3
        assert all(s["m_Type"].endswith(".Vector1MaterialSlot") for s in slots)
    assert outputs == {"SurfaceDescription.BaseColor", "Multiply", powers[0]["m_Name"]}

    def destinations(node, port):
        return [(nodes[e["m_InputSlot"]["m_Node"]["m_Id"]], e["m_InputSlot"]["m_SlotId"])
                for e in edges if e["m_OutputSlot"]["m_Node"]["m_Id"] == node["m_ObjectId"]
                and e["m_OutputSlot"]["m_SlotId"] == port]

    pack = next(b for b in blocks if b.get("m_FunctionName") == "AarisPackDetailGround")
    [(interpolator, _)] = destinations(pack, 3)
    assert interpolator["m_SerializedDescriptor"] == "VertexDescription.TerrainColorMatch#4"
    assert [(n.get("m_FunctionName"), p) for n, p in destinations(ground, 4)] == [
        ("AarisDetailPositivePower", 0)]
    keep = next(b for b in blocks if b.get("m_FunctionName") == "AarisDetailKeepCanopyNormal")
    branches = destinations(keep, 3)
    assert len(branches) == 2 and all(n["m_Name"] == "Branch" and p == 0 for n, p in branches)
    assert any(n["m_Name"] == "PseudoSubsurface"
               for branch, _ in branches for n, _ in destinations(branch, 3))
    [(frame, port)] = destinations(interaction[0], 5)
    assert frame["m_FunctionName"] == "AarisDetailCanopyFrame" and port == 8

    # A native warning in every pass came from Wind's UV1.y power, not
    # the three top-level distance/height powers. Preserve its actual scalar
    # inputs and keep the domain guard free of any render-pipeline include.
    wind_blocks = [json.loads(chunk) for chunk in re.split(r"\n\s*\n(?=\{)",
        (FOLIAGE / "SubGraphs/Wind.shadersubgraph").read_text())]
    wind_nodes = {b["m_ObjectId"]: b for b in wind_blocks if "m_ObjectId" in b}
    wind_power = next(b for b in wind_blocks if b.get("m_FunctionName") == "AarisWindPositivePower")
    assert wind_power["m_SourceType"] == 1 and wind_power["m_FunctionSource"] == ""
    assert re.fullmatch(r"Out\s*=\s*pow\(abs\(A\),\s*B\);\s*", wind_power["m_FunctionBody"])
    assert all(wind_nodes[s["m_Id"]]["m_Type"].endswith(".Vector1MaterialSlot")
               for s in wind_power["m_Slots"])

    def wind_input(node, port):
        sources = [e["m_OutputSlot"] for e in wind_blocks[0]["m_Edges"]
                   if e["m_InputSlot"]["m_Node"]["m_Id"] == node["m_ObjectId"]
                   and e["m_InputSlot"]["m_SlotId"] == port]
        assert len(sources) == 1
        return wind_nodes[sources[0]["m_Node"]["m_Id"]]

    uv_y = wind_input(wind_power, 0)
    assert uv_y["m_Type"].endswith(".SwizzleNode") and uv_y["convertedMask"] == "y"
    uv = wind_input(uv_y, 0)
    assert uv["m_Type"].endswith(".UVNode") and uv["m_OutputChannel"] == 1
    exponent = wind_input(wind_power, 1)
    assert exponent["m_Type"].endswith(".ClampNode")
    exponent_slots = {wind_nodes[s["m_Id"]]["m_Id"]: wind_nodes[s["m_Id"]]
                      for s in exponent["m_Slots"]}
    assert math.isclose(exponent_slots[1]["m_Value"]["x"], .1, abs_tol=1e-7)
    assert exponent_slots[2]["m_Value"]["x"] == 16.0


def grass_range_replay(source):
    """Run the production patch decision against the per-root fallback in float32."""
    start = source.index("private const float RootMargin")
    stop = source.index("private void AppendPatch(", start)
    predicate = source.index("private static bool IsCollapsed(")
    return source[start:stop] + source[predicate:source.index(";", predicate) + 1] + """
    record struct Vector3(float x, float y, float z) {
        public static Vector3 one => new(1,1,1);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x-b.x,a.y-b.y,a.z-b.z);
        public static Vector3 operator *(Vector3 a, float b) => new(a.x*b,a.y*b,a.z*b);
    }
    static void CheckNearGrass() {
        // Pan around the four-tile seam and descend through the 72 m fade.
        // Compare the original expanded-box prefilter with the root-only path.
        int tested = 0, before = 0, after = 0, retained = 0;
        const float step = 15.625f, half = step * .5f, outerSq = 72 * 72;
        for (int frame = 0; frame < 360; ++frame) {
            float angle = frame * Mathf.PI / 90f;
            float eyeX = Mathf.Sin(angle) * 21, eyeZ = Mathf.Cos(angle) * 21;
            float eyeY = frame < 180 ? 90f - frame * .5f : 1.7f;
            float inv = frame % 2 == 0 ? 1f / 1600 : 1f / 1024;
            for (int i = -6; i <= 6; ++i)
            for (int j = -6; j <= 6; ++j) {
                float x = (Mathf.Floor(eyeX / step) + i) * step;
                float z = (Mathf.Floor(eyeZ / step) + j) * step;
                float rise = (i + j + 12) % 4;
                var delta = new Vector3(x + half - eyeX, rise - eyeY, z + half - eyeZ);
                float radius = RootMargin + ((i + 6) % 3 == 0 ? .012f : 4.72f);
                var extent = new Vector3(half + radius, rise + radius, half + radius);
                float dx = Mathf.Max(0, Mathf.Abs(delta.x) - extent.x);
                float dy = Mathf.Max(0, Mathf.Abs(delta.y) - extent.y);
                float dz = Mathf.Max(0, Mathf.Abs(delta.z) - extent.z);
                bool old = dx*dx + dy*dy + dz*dz <= outerSq;
                bool current = RootRange(delta, extent, radius, inv, outerSq, out bool all);
                ++tested;
                if (old) ++before;
                if (current) ++after;
                for (int k = 0; k < 64; ++k) {
                    float rx = x + ((k & 7) * 32 + .5f) * step / 256 - eyeX;
                    float rz = z + ((k >> 3) * 32 + .5f) * step / 256 - eyeZ;
                    float ry = ((k & 1) * 2) * rise - eyeY;
                    bool keep = !IsCollapsed(rx*rx + ry*ry + rz*rz, inv, outerSq);
                    if ((old && keep) != (current && (all || keep)))
                        throw new Exception("Near grass changed during descent or turn");
                    if (keep) ++retained;
                }
            }
        }
        if (after >= before || retained == 0) throw new Exception("Missing near rejection");
        Console.WriteLine($"NEAR_GRASS patches={tested} frustum={before}->{after} retained={retained}");
    }
    static void CheckRootRange() {
        var rng = new Random(615);
        float Sample(float length) => (float)rng.NextDouble() * length;
        // The old 4 m silhouette padding admitted a band 2 m past the
        // fade. The squared-distance tolerance must still keep a grazing root.
        if (ScopeRootsInRange(new Vector3(0, 0, 270), 8, 1, 260 * 260) ||
            ScopeRootsInRange(new Vector3(0, 263, 0), 8, 1, 260 * 260) ||
            !ScopeRootsInRange(new Vector3(268.021f, 0, 0), 8, 1, 260 * 260))
            throw new Exception("Incorrect scope root boundary");
        int full = 0, empty = 0, mixed = 0;
        for (int i = 0; i < 60000; ++i) {
            float step = i % 2 == 0 ? 15.625f : 12f;
            float half = step * .5f;
            float radius = RootMargin + Sample(4.73f);
            float inner = (i % 3) switch { 0 => 32f, 1 => 40f, _ => 64f };
            float outer = (i & 4) == 0 ? 72f : 260f;
            float inv = 1f / (inner * inner);
            float baseX = Sample(2000) - 1000, baseZ = Sample(2000) - 1000;
            float low = Sample(250), high = low + Sample(20);
            float cx = baseX + half, cy = (high + low) * .5f, cz = baseZ + half;
            float eyeX = cx + Sample(32) - 16, eyeY = cy + Sample(16) - 8;
            float distance = (i % 5) switch {
                0 => inner * .5f, 1 => outer, 2 => 40f, 3 => 0f, _ => Sample(outer + 32)
            };
            float eyeZ = cz + distance + Sample(step * 2) - step;
            var delta = new Vector3(cx - eyeX, cy - eyeY, cz - eyeZ);
            var extent = new Vector3(half + radius, (high - low) * .5f + radius, half + radius);
            bool admitted = ScopeRootsInRange(delta, half, (high - low) * .5f, outer * outer);
            bool any = RootRange(delta, extent, radius, inv, outer * outer, out bool all);
            if (all) ++full; else if (!any) ++empty; else ++mixed;
            if (all && !any) throw new Exception("Contradictory patch classification");
            for (int k = 0; k < 64; ++k) {
                // Include all eight extreme corners and the packed byte grid.
                int u = k < 8 ? (k & 1) * 255 : rng.Next(256);
                int v = k < 8 ? ((k >> 1) & 1) * 255 : rng.Next(256);
                float rootY = k < 8 ? (k < 4 ? low : high) : low + Sample(high - low);
                float dx = baseX + (u + .5f) * (step / 256f) - eyeX;
                float dy = rootY - eyeY;
                float dz = baseZ + (v + .5f) * (step / 256f) - eyeZ;
                bool keep = !IsCollapsed(dx * dx + dy * dy + dz * dz, inv, outer * outer);
                if (keep && !admitted) throw new Exception("Scope filter lost a visible root");
                if ((all && !keep) || (!any && keep)) throw new Exception("Fade mismatch");
            }
        }
        if (full == 0 || empty == 0 || mixed == 0) throw new Exception("Missing patch case");
        Console.WriteLine($"GRASS_RANGE full={full} empty={empty} mixed={mixed} roots=3840000");
    }
"""


def grass_plane_replay(source):
    """Replay the production selector on flat and sloped patches, including diagonal cuts."""
    start = source.index("private int CuttingPlane(")
    stop = source.index("private static bool OutsidePlane(", start)
    return source[start:stop] + """
    record struct Bounds(Vector3 center, Vector3 extents);
    record struct Plane(Vector3 normal, float distance) {
        public float GetDistanceToPoint(Vector3 p) =>
            normal.x*p.x + normal.y*p.y + normal.z*p.z + distance;
    }
    Plane[] planes = new Plane[4];
    void CheckPatchPlanes() {
        var rng = new Random(610);
        float Sample(float n) => (float)rng.NextDouble() * n;
        int skipped = 0, retained = 0, promoted = 0;
        for (int i = 0; i < 20000; ++i) {
            var c = new Vector3(Sample(2000)-1000, Sample(250), Sample(2000)-1000);
            float half = 7.8125f, rise = i % 2 == 0 ? 0 : Sample(12);
            float radius = RootMargin + Sample(4.73f);
            var bounds = new Bounds(c, new Vector3(half+radius,rise+radius,half+radius));
            for (int j = 0; j < 4; ++j) {
                float yaw = Sample(6.28f), y = Sample(2)-1, h = Mathf.Sqrt(1-y*y);
                var n = new Vector3(h*Mathf.Cos(yaw), y, h*Mathf.Sin(yaw));
                // Deliberately order the nearest two by distance, NOT projected extent.
                float d = j < 2 ? j*6 + Sample(5) : 30 + j;
                planes[j] = new Plane(n, d - new Plane(n, 0).GetDistanceToPoint(c));
            }
            int first = CuttingPlane(bounds, radius, out int second);
            if (first == 1) ++promoted;
            for (int j = 0; j < 2; ++j) {
                if (first == j || second == j) { ++retained; continue; }
                ++skipped;
                // Signed distance is affine, so its minimum is at a box corner.
                for (int k = 0; k < 8; ++k) {
                    var corner = new Vector3(c.x + ((k&1)==0 ? half : -half),
                        c.y + ((k&2)==0 ? rise : -rise), c.z + ((k&4)==0 ? half : -half));
                    if (planes[j].GetDistanceToPoint(corner) < 0)
                        throw new Exception("Omitted a cutting plane");
                }
            }
        }
        if (skipped == 0 || promoted == 0 || retained == 0) throw new Exception("Missing plane case");
        Console.WriteLine($"GRASS_PLANES skipped={skipped} retained={retained} promoted={promoted}");
    }
"""


def check_scope_cache():
    """Replay candidate IDs after culling. One decode per cold patch in a fixed view."""
    import os
    import shutil
    import subprocess
    import tempfile

    source = (ROOT / "Assets/AarisWorld/Scripts/AarisDistantGrass.cs").read_text()
    near = source.split("private void Submit(", 1)[1].split("private struct RowPlane", 1)[0]
    assert "cell.bounds.SqrDistance" not in near, "Duplicate per-patch distance check"
    assert "checkFrustum: true" in near and "checkFrustum: false" in source
    body = source.split("private void AppendPatch(", 1)[1].split("private int CuttingPlane(", 1)[0]
    assert body.index("if (!RootRange(") < body.index("checkFrustum && !GeometryUtility.TestPlanesAABB") < body.index("CuttingPlane(")
    # Dense flat 64-column tile, eye at (500,500) looking east, 8.26 degrees, 2:1.
    # Keep the padded horizontal bounds, just as for the scoped height bands.
    tangent = math.tan(math.radians(8.26 / 2))
    step = 1000 / 64
    half = step / 2 + 4

    def cone(aspect):
        reach = min(72 + 188 * (.268 - tangent) / .196, math.sqrt(11000 / (aspect * tangent)))
        patches = []
        for z in range(64):
            for x in range(39, 64):
                forward = (x + .5) * step - 500
                lateral = abs((z + .5) * step - 500)
                if lateral - half > (forward + half) * aspect * tangent:
                    continue
                if (forward - half)**2 + max(0, lateral - half)**2 <= reach**2:
                    patches.append(z * 64 + x)
        return patches

    patches = cone(2)
    wide = cone(20 / 9)
    assert len(patches) == 52
    assert len(wide) == 56
    direct = [None] * 57
    misses = 0
    for patch in patches * 120:
        slot = patch % 57
        misses += direct[slot] != patch
        direct[slot] = patch
    assert misses == 2908
    assert "int slot = SelectScopeSlot(" in source, f"Direct mapping re-decodes {misses - len(patches)} patches"
    assert source.index("if (!ScopeRootsInRange(") < source.index("int slot = SelectScopeSlot(")
    assert "scopeUse[slot] = scopePass;" in source and "++scopePass" in source
    assert "scopeUse = new uint[scopeSlots.Length]" in source
    assert "cell.tile == tileIndex + 1 && cell.patch == patch" in source
    if not shutil.which("dotnet"):
        if os.environ.get("GITHUB_ACTIONS") == "true":
            raise RuntimeError("Scope selector QA requires the dotnet SDK on CI")
        print("Scope selector execution skipped (dotnet SDK unavailable)")
        return

    # Compile the production range and cache decisions without requiring a Unity install.
    start = source.index("private int SelectScopeSlot(")
    end = "\n        }"
    selector = source[start:source.index(end, start) + len(end)]
    program = """
using System;
using Mathf = System.MathF;
class Replay {
    struct Slot { public int tile, patch, count; }
    Slot[] scopeSlots;
    uint[] scopeUse;
    byte[] scopeHints;
    uint scopePass;
    """ + selector + grass_range_replay(source) + grass_plane_replay(source) + """
    int ReplayView(int capacity, int[] patches, int tiles, bool countWarmRoots = false) {
        scopeSlots = new Slot[capacity];
        scopeUse = new uint[capacity];
        scopeHints = new byte[1024];
        int misses = 0, warmRoots = 0;
        scopePass = uint.MaxValue - 5;
        for (int pass = 0; pass < 120; ++pass) {
            unchecked { ++scopePass; }
            for (int tile = 0; tile < tiles; ++tile)
            foreach (int patch in patches) {
                int index = SelectScopeSlot(tile, patch, 4096);
                scopeUse[index] = scopePass;
                ref Slot cell = ref scopeSlots[index];
                if (cell.tile == tile + 1 && cell.patch == patch) continue;
                ++misses;
                cell.tile = tile + 1;
                cell.patch = patch;
                cell.count = countWarmRoots && patch % 5 == 0 ? 1 : 64;
                if (pass > 0) warmRoots += cell.count;
            }
        }
        return countWarmRoots ? warmRoots : misses;
    }
    static void Main() {
        CheckRootRange();
        CheckNearGrass();
        var replay = new Replay();
        replay.CheckPatchPlanes();
        // 60 occupied patches competing for 57 slots, every fifth patch sparse.
        int[] band = new int[60];
        for (int i = 0; i < band.Length; i++) band[i] = i;
        int decoded = replay.ReplayView(57, band, 1, countWarmRoots: true);
        Console.WriteLine($"SCOPE_OVERFLOW warmRoots={decoded}");
        if (decoded < 3 * 119 || decoded > 64 * 119)
            throw new Exception("Expected at most one dense patch worth of redecodes per warm view on average");
        int[] dense = { """ + ",".join(map(str, patches)) + """ };
        int[] wide = { """ + ",".join(map(str, wide)) + """ };
        int wideMisses = replay.ReplayView(57, wide, 1);
        Console.WriteLine($"SCOPE_WIDE patches={wide.Length} decodes={wideMisses}");
        // Allow one warmup pass for placement conflicts, never a recurring miss.
        if (wideMisses > wide.Length + 1)
            throw new Exception("Repeatedly decoding the same 20:9 scope");
        int misses = replay.ReplayView(57, dense, 1);
        Console.WriteLine($"SCOPE_CACHE direct=2908 bounded={misses}");
        if (misses != dense.Length ||
            replay.ReplayView(57, new int[] {1902, 1959}, 4) != 8 ||
            replay.ReplayView(1, dense, 1) != dense.Length * 120)
            throw new Exception("Unexpected scope replacement or tile alias");
    }
}
"""
    with tempfile.TemporaryDirectory() as folder:
        major = int(subprocess.check_output(["dotnet", "--version"], text=True).split(".")[0])
        project = Path(folder) / "Replay.csproj"
        project.write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                           f'<OutputType>Exe</OutputType><TargetFramework>net{major}.0</TargetFramework>'
                           '</PropertyGroup></Project>')
        (Path(folder) / "Program.cs").write_text(program)
        subprocess.run(["dotnet", "run", "--project", str(project)], check=True, timeout=90)


def check_distant_grass():
    world = ROOT / "Assets/AarisWorld"
    source = (world / "Scripts/AarisDistantGrass.cs").read_text()
    bake = (world / "Editor/AarisDistantGrassBake.cs").read_text()
    shader = (FOLIAGE / "AarisDistantGrass.shader").read_text()
    material = (world / "Generated/DistantGrass.mat").read_text()
    guid, = re.findall(r"^guid: (\w+)$", (FOLIAGE / "AarisDistantGrass.shader.meta").read_text(), re.M)
    assert guid in material and "m_EnableInstancingVariants: 1" in material
    assert shader.count("BladePosition(input, root)") == 2
    assert '"LightMode"="DepthOnly"' in shader and '"ShadowCaster"' not in shader
    assert "ComputeDetailInstanceTransforms" in bake and "ComputeDetailInstanceTransforms" not in source
    assert "BuildTarget.Android" in bake and "scene.path != AarisMatchLoading.WorldScenePath" in bake
    assert source.index("Fill(ref cell") < source.index("GeometryUtility.TestPlanesAABB")
    # Palette and silhouette travel with the same root through both passes.
    # Check both ends of the quantised range and every orientation sign.
    assert "RootBytes = 6" in source and "mesh.SetUVs(0, crown)" in source
    assert "m.m20 = -m.m02;" in source and "m.m00 = m.m22 =" in source
    assert "UNITY_MATRIX_M[0].z != 0.0 ? input.crownOS : input.positionOS" in shader
    assert "UNITY_MATRIX_M[0].x + UNITY_MATRIX_M[0].z < 0.0" in shader
    assert 'name == "Bush_Twig"' in bake and 'name.StartsWith("Heather_"' in bake
    assert 'diagonal[i] = name == "Bush_Red" || heather;' in bake
    assert "shrub && !diagonal ? 0f : signedAxis" in source
    assert "m.m02 = diagonal ? axis : shrub ? signedAxis : 0f;" in source
    assert "if (UNITY_MATRIX_M[0].z < 0.0)" in shader and "blade.y = input.positionOS.y;" in shader
    assert "else if (UNITY_MATRIX_M[0].x < 0.0)" in shader
    # Independent axis signs distinguish all six families. A nearly zero
    # width must never change the shape, dry grass or red bush decoding.
    profiles = [
        (False, False, False, (1, 0)), (False, False, True, (-1, 0)),
        (True, False, False, (0, 1)), (True, False, True, (0, -1)),
        (True, True, False, (1, 1)), (True, True, True, (-1, 1)),
    ]
    for shrub, diagonal, alternate, signs in profiles:
        for w in range(1, 128):
            for h in (1, 63 if shrub else 127):
                width_code = w | (128 if alternate else 0)
                height_code = h | (128 if shrub else 0) | (64 if diagonal else 0)
                width = (width_code & 127) * (6.4 if height_code >= 128 else 1.6) / 127
                axis = width / math.sqrt(2) if height_code >= 192 else width
                signed = -axis if width_code >= 128 else axis
                x = 0 if 128 <= height_code < 192 else signed
                z = axis if height_code >= 192 else signed if height_code >= 128 else 0
                assert ((x > 0) - (x < 0), (z > 0) - (z < 0)) == signs
                assert (z != 0, x + z < 0, z != 0 and x > 0) == (
                    shrub, alternate and not diagonal, diagonal and not alternate)
                assert math.isclose(x*x + z*z, width*width)
                assert height_code & (63 if shrub else 127) == h
    # Each axis wraps independently. No two patches in the live window can
    # occupy the same slot, also when crossing zero on either island seam.
    side = int(re.search(r"const int Side = (\d+)", source)[1])
    outer = int(re.search(r"const float Outer = (\d+)f", source)[1])
    assert "float start = range * (50f / Outer);" in source
    assert "1f / (drawRangeSq - start * start)" in source
    assert "saturate((d2 - _AarisGrassFarFade.x) * _AarisGrassFarFade.y)" in shader
    assert "float farFade = 1.0 - t * t * (3.0 - 2.0 * t);" in shader
    assert outer == 72 and "MaxScopeRange = 260f" in source
    assert "ReferenceEquals(camera, scopeCamera)" in source
    assert "int start = slots.Length * PatchCapacity;" in source
    assert "scopeSlots = new Slot[Side * Side + 1 - slots.Length]" in source
    assert "cell.tile == tileIndex + 1 && cell.patch == patch" in source
    assert "resident = new Matrix4x4[(Side * Side + 1) * PatchCapacity]" in source
    assert "heightBands[band] = Math.Min(heightBands[band], high)" in bake
    assert "heightBands[band + 1] = Math.Max(heightBands[band + 1], high)" in bake
    for elevation in range(65536):
        low = (elevation >> 8) * 256
        assert low <= elevation < low + 256
    for step in (12, 1000 / 64):
        radius = math.ceil(outer / step) + 1
        near_side = radius * 2 + 1
        assert side**2 + 1 - near_side**2 == (1 if step == 12 else 57)
        for centre in (-64, -1, 0, 1, 63, 64):
            indices = range(centre - radius, centre + radius + 1)
            assert len({i % side for i in indices}) == len(indices)
            for lead in (0, 1, 11, 17):
                # A scoped row can begin before the near square. Empty
                # patches and clipped entries must still advance the column.
                column = (indices.start - lead) % near_side
                occupied = set()
                for x in range(indices.start - lead, indices.stop):
                    if x in indices:
                        assert column == x % near_side
                        occupied.add(column)
                    column = 0 if column + 1 == near_side else column + 1
                assert len(occupied) == near_side
            assert radius * step >= outer + step

    def ramp(value):
        t = min(1, max(0, value))
        return t * t * (3 - 2 * t)

    # The actual shader's exactly collapsed envelope is the CPU filter's
    # legal rejection domain. Keep the conservative rounding margins and
    # the fully visible two-span bulk-copy path tied to this contract.
    assert "smoothstep(0.25, 1.0, d2 * _AarisGrassInvRangeSq)" in shader
    assert "dot(offset, offset)" in shader
    assert "blade.y *=" not in shader and "blade.xz = lerp(stem, blade.xz, width);" in shader
    assert "float width = saturate(weight * 4.0 - rank * 3.0);" in shader
    assert "ranks[3*i] = ranks[3*i+1] = ranks[3*i+2]" in source
    # All three corners of each blade share their collapse line and rank.
    # All 16 are present at full coverage. Zoom and camera position cannot
    # shuffle their order. No temporal randomness or vertical animation.
    for seed in (0, .013, .07, .33, .76, .999):
        ranks = [((i*7 % 16)/16 + seed) % 1 for i in range(16)]
        assert len(set(ranks)) == 16
        last = 0
        for step in range(101):
            widths = [min(1, max(0, .04*step - rank*3)) for rank in ranks]
            if step in (0, 100):
                assert all(w == step / 100 for w in widths)
            assert last <= sum(widths) <= last + .25
            last = sum(widths)
    near_cut = float(re.search(r"distanceSquared \* inverseRangeSq < (\.\d+)f", source)[1])
    far_margin = float(re.search(r"distanceSquared > outerSq \+ (\d+)f", source)[1])
    assert 0 < near_cut < .25 and far_margin > 0
    assert "farthestSq * inverseRangeSq < .2499f" in source
    assert "nearestSq * inverseRangeSq >= .25f && farthestSq <= drawRangeSq" in source
    # A frustum edge does not imply a fade boundary. A complete patch
    # centred at 40 m is in range even when the camera cuts through it.
    patch = source.split("private void AppendPatch(", 1)[1].split("private int CuttingPlane(", 1)[0]
    assert "if (!allInRange)" in patch, "Edge patches still test every root distance"
    assert patch.index("if (!allInRange)") < patch.index("float dx = m.m03") < patch.index("IsCollapsed(")
    assert "edge < 0 && allInRange" in patch
    assert "if (!RootRange(" in patch and "cell.radius" in patch
    assert "OutsidePlane(in m, in plane)" in patch and "OutsidePlane(in m, in second)" in patch
    assert "AppendFullyVisiblePatch(in cell, start);" in source
    assert "Array.Copy(resident, start, batch, visibleCount, first)" in source
    assert "Array.Copy(resident, start + first, batch, 0, remaining)" in source
    assert "dx * dx + dy * dy + dz * dz" in source
    for end in (32, 36, 40, 48 * 1.2 - 4, 64):
        last = 0
        for tenth in range(801):
            d = tenth / 10
            near = ramp((d*d/(end*end) - .25) / .75)
            far = 1 - ramp((d*d - 50**2) / (outer**2 - 50**2))
            weight = near * (2 - near) * far
            assert 0 <= weight <= 1 and abs(last - weight) < .02
            if d <= end * .5 or d >= outer:
                assert weight == 0
            if d*d/(end*end) < near_cut or d*d > outer*outer + far_margin:
                assert weight == 0, "CPU culled positive shader coverage"
            if d <= 50:
                assert (1 - near) + weight >= 1 - 1e-6
            if 20 <= d <= 60:
                assert (1 - near) + weight > .5
            last = weight


def check_interaction():
    shader = (FOLIAGE / "CustomFunctions/AarisGrassInteraction.hlsl").read_text()
    motor = (ROOT / "Assets/AarisWorld/Scripts/AarisVehicleSession.cs").read_text()
    scatter = (ROOT / "Assets/AarisWorld/Scripts/AarisTacticalBushScatter.cs").read_text()
    assert "_AarisPaintedCanopies > 0.0 && _AarisGrassInvRangeSq > 0.0" in shader
    assert "coverProperties.SetFloat(AarisDistantGrass.CanopyId, 0f)" in scatter
    assert "matProps = coverProperties" in scatter
    # The fade must run without a nearby interactor, including before landing.
    # Ordinary grass shares its graph with shrubs and persistent rifle cover.
    assert shader.index("Profile.x < 0.001 && _AarisGrassInvRangeSq > 0.0") < shader.index(
        "float3 eye = _WorldSpaceCameraPos.xyz - pivot;") < shader.index(
        "dot(eye, eye) * _AarisGrassInvRangeSq") < shader.index(
        "Out.xz *= 1.0 - t * t * (3.0 - 2.0 * t);") < shader.index(
        "float inverseRadiusSq = _AarisGrassInteractor.w;")
    for end in (40, 48 * 1.2 - 4, 64):
        last = 1
        for step in range(0, 801):
            distance = step / 10
            t = min(1, max(0, (distance ** 2 / end ** 2 - .25) * (4 / 3)))
            size = 1 - t * t * (3 - 2 * t)
            assert 0 <= size <= last and last - size < .01
            if distance <= 20:
                assert size == 1
            if distance >= end:
                assert size == 0
            last = size
    assert "void AarisGrassInteraction_float" in shader
    assert "float4 _AarisGrassInteractor;" in shader
    assert "float inverseRadiusSq = _AarisGrassInteractor.w;" in shader
    assert "float radial = d2 * inverseRadiusSq;" in shader
    assert "TransformWorldToObjectDir" in shader
    assert "saturate(BasePositionOS.y)" in shader
    assert "falloff * falloff * vertical * 0.45" in shader
    assert "Out += offsetOS * (height * height)" in shader
    assert "BendSlopeOS = clamp(offsetOS * (2.0 * height * inverseHeight)" in shader
    assert "saturate((1.8 - heightDelta) * 1.25)" in shader
    # Shader work on unrelated floors/slopes is rejected before per-leaf
    # object-to-world transforms. The old conjunctive bound is equivalent.
    assert "UNITY_BRANCH if (heightDelta >= 1.8)" in shader
    assert "float3 pivot = float3(UNITY_MATRIX_M[0].w, UNITY_MATRIX_M[1].w, UNITY_MATRIX_M[2].w);" in shader
    assert "TransformObjectToWorld(float3(0.0, 0.0, 0.0))" not in shader
    assert shader.index("float heightDelta = abs(pivot.y") < shader.index(
        "TransformObjectToWorld(BasePositionOS).xz")
    assert "if (radial < 1.0)" in shader
    assert shader.index("Out = WindPositionOS;") < shader.index(
        "UNITY_BRANCH if (heightDelta >= 1.8)")
    for vertical_delta in (0.0, 0.8, 1.799999, 1.8, 1.800001, 4.0):
        for radial in (0.0, 0.25, 0.999999, 1.0, 1.000001, 4.0):
            old_contact = radial < 1.0 and vertical_delta < 1.8
            new_contact = vertical_delta < 1.8 and radial < 1.0
            assert old_contact == new_contact

    assert "float falloff = 1.0 - radial;" in shader
    assert "radius * radius" not in shader and "d2 / r2" not in shader
    assert "vertical = vertical * vertical * (3.0 - 2.0 * vertical)" in shader
    assert "rsqrt(d2 + 0.0144)" in shader
    assert "rcp(max(GroundHeight, 0.05))" in shader
    assert "BasePositionOS.y * inverseHeight" in shader
    assert "TransformObjectToWorld(BasePositionOS).xz" in shader
    assert "min(1.0, max(GroundHeight, 0.25))" in shader
    assert not any(term in shader for term in ("RWTexture", "ComputeBuffer", "Raycast", "Collider"))
    assert "Shader.SetGlobalVector(GrassInteractorId, next)" in motor
    assert "FootGrassInverseRadiusSq = 1f / (1.25f * 1.25f)" in motor
    assert "VehicleGrassInverseRadiusSq = 1f / (2.6f * 2.6f)" in motor
    assert "new Vector4(p.x, p.y, p.z, FootGrassInverseRadiusSq)" in motor
    assert "new Vector4(p.x, p.y, p.z, VehicleGrassInverseRadiusSq)" in motor
    assert "footMotor.transform.position" in motor
    assert "car.transform.position" in motor
    assert "Shader.SetGlobalVector(GrassInteractorId, Vector4.zero)" in motor


def check_red_bush_broadphase():
    """Stress-test the native and FBX LOD bounds; no reachable card is rejected."""
    from math import cos, sin, pi
    from random import Random
    shader = (FOLIAGE / "CustomFunctions/AarisGrassInteraction.hlsl").read_text()
    for term in ("abs(GroundHeight - 2.13) < 0.002",
                 "float3(2.30, 2.20, 2.50)",
                 "dot(abs(UNITY_MATRIX_M[0].xyz), maxAbsRedBushOS)",
                 "dot(abs(UNITY_MATRIX_M[2].xyz), maxAbsRedBushOS)",
                 "float2 outside = max(abs(delta) - spanXZ, 0.0)",
                 "dot(outside, outside) * inverseRadiusSq >= 1.0"):
        assert term in shader
    broadphase = shader[shader.index("const float3 maxAbsRedBushOS"):
                        shader.index("delta = TransformObjectToWorld(BasePositionOS).xz")]
    assert "rsqrt(" not in broadphase and "contactRadius" not in broadphase
    assert shader.index("dot(outside, outside) * inverseRadiusSq") < shader.index(
        "TransformObjectToWorld(BasePositionOS).xz")
    # Measured from Unity AssetDatabase: painted bush + standalone LOD0/1/2.
    models = [
        ((0., 1.017657, 0.), (2.20198035, 1.11452365, 1.784371)),
        ((-.0244450569, 1.017657, -.6276578), (2.20198035, 1.11452365, 1.784371)),
        ((-.0353512764, 1.01483321, -.627658367), (2.21810246, 1.1228416, 1.78437042)),
        ((-.0353508, 1.014833, -.5967015), (2.218102, 1.12284184, 1.81532729)),
    ]
    bounds = (2.30, 2.20, 2.50)
    for center, extent in models:
        assert all(abs(c) + e < bound for c, e, bound in zip(center, extent, bounds))
    rng = Random(251126)
    def dot(a, b): return sum(x*y for x, y in zip(a, b))
    for i in range(10000):
        center, extent = models[i % 4]
        # Arbitrary matrices include rotation, tilt, mirrors, nonuniform scaling.
        mx = [rng.uniform(-4, 4) for _ in range(3)]
        mz = [rng.uniform(-4, 4) for _ in range(3)]
        point = [c + rng.uniform(-e, e) for c, e in zip(center, extent)]
        x, z = dot(mx, point), dot(mz, point)
        sx = dot([abs(v) for v in mx], bounds)
        sz = dot([abs(v) for v in mz], bounds)
        assert abs(x) <= sx + 1e-6 and abs(z) <= sz + 1e-6
        radius = (1.25, 2.6, 5.)[i % 3]
        angle = rng.uniform(-pi, pi)
        dist = radius * rng.uniform(0, .9999)
        px, pz = x + cos(angle)*dist, z + sin(angle)*dist
        assert (px-x)**2 + (pz-z)**2 < radius*radius
        assert abs(px) <= sx + radius + 1e-5
        assert abs(pz) <= sz + radius + 1e-5
        # Closest-AABB distance cannot exceed distance to this reachable card.
        ox = max(abs(px) - sx, 0.0)
        oz = max(abs(pz) - sz, 0.0)
        assert (ox*ox + oz*oz) / (radius*radius) < 1.0

    # Corner-only points accepted by the old radius-expanded square can be
    # rejected by the tighter rounded envelope, still without a square root.
    tightened = 0
    for _ in range(4000):
        sx, sz = rng.uniform(.2, 6), rng.uniform(.2, 6)
        radius = rng.choice((1.25, 2.6, 5.0))
        px = rng.uniform(-sx-radius, sx+radius)
        pz = rng.uniform(-sz-radius, sz+radius)
        old_reject = abs(px) > sx + radius or abs(pz) > sz + radius
        ox, oz = max(abs(px)-sx, 0.0), max(abs(pz)-sz, 0.0)
        new_reject = (ox*ox + oz*oz) >= radius*radius
        assert not old_reject
        tightened += int(new_reject)
    assert tightened > 0


def check_mobile_transmission():
    shader = (FOLIAGE / "CustomFunctions/PseudoSubsurface.hlsl").read_text()
    assert shader.count("Out = pow(abs(A), B);") == 2
    transmission = shader[shader.index("void PseudoSubsurface_half"):]
    assert "GetMainLight()" in transmission
    assert "GetCameraPositionWS()" in transmission
    assert transmission.index("half3 result = 0.0h;") < transmission.index("distanceSq < 8100.0")
    assert transmission.index("distanceSq < 8100.0") < transmission.index("GetMainLight()")
    assert "0.00016460905" in transmission and ") * illusionFade;" in transmission
    assert "skyFill" in transmission and "rim" in transmission and "hemiFill" in transmission
    assert "acos(" not in transmission and "pow(" not in transmission
    assert "TransformWorldToShadowCoord" not in shader
    assert "void AarisDetailGround_half" in shader
    assert "saturate(1.0h - 2.0h * Height01)" in shader
    assert "lerp(rootedColor, terrainColor, fade)" in shader
    assert "Height01 = TerrainColorAndHeight.w" in shader
    assert "TransmissionColor = Out * (0.20h + 0.80h * heightMask)" in shader
    assert "0.25h * SSRadius.x" in shader
    # Both sides now share the sky-facing frame, including neutral grass.
    keep = shader.split("void AarisDetailKeepCanopyNormal_half", 1)[1].split("\n}", 1)[0]
    assert "Out = true;" in keep and "Out = FrontFace" not in keep
    assert "contact * contact * (3.0h - 2.0h * contact)" in shader
    assert "unity_SHAr.w, unity_SHAg.w, unity_SHAb.w" in shader
    assert "ambient * skyFill * hemiFill" in shader
    assert "0.035h + 0.020h * up" in shader
    assert "+ 0.10h * rim * (0.35h + 0.65h * back);" in shader


def check_ground_transmission_edge_gate_math():
    """Ground foliage edge glow is backlight-biased without extra peak energy."""
    from math import isfinite
    for rstep in range(101):
        radius = rstep / 100.0
        for i in range(-100, 101):
            ndl = i * 0.01
            back = max(0.0, min(1.0, (radius - ndl) / (1.0 + radius)))
            wrapped = back * back * (3.0 - 2.0 * back)
            rim = (1.0 - min(1.0, abs(ndl))) ** 2
            old = (0.14 + 0.23 * radius) * wrapped + 0.10 * rim
            new = ((0.14 + 0.23 * radius) * wrapped
                   + 0.10 * rim * (0.35 + 0.65 * back))
            assert isfinite(new) and 0.0 <= new <= old + 1e-12
    radius = 0.75
    def lobe(ndl):
        back = max(0.0, min(1.0, (radius - ndl) / (1.0 + radius)))
        wrapped = back * back * (3.0 - 2.0 * back)
        rim = (1.0 - min(1.0, abs(ndl))) ** 2
        return ((0.14 + 0.23 * radius) * wrapped
                + 0.10 * rim * (0.35 + 0.65 * back))
    assert lobe(-0.5) > lobe(0.5)


def check_ground_site_macro_tone_math():
    """Ground-foliage site tint stays subtle, finite and neutral for grass."""
    from math import isfinite
    for profile in (0.0, 0.35, 0.52, 0.86, 0.92, 1.0):
        for r in (0.0, 0.5, 1.0):
            for g in (0.0, 0.5, 1.0):
                for b in (0.0, 0.5, 1.0):
                    macro = max(-.35, min(.35,
                        (r*.25 + g*.55 + b*.20 - .45)*.65 + (r-b)*.35)) * profile
                    for seed in (0.0, .5, 1.0):
                        v = (seed-.5) * profile
                        factors = (1+v*.10+macro*.055,
                                   1+v*.07+macro*.045,
                                   1-v*.05-macro*.030)
                        assert all(isfinite(x) and .92 < x < 1.08 for x in factors)
                        if profile == 0.0:
                            assert factors == (1.0, 1.0, 1.0)


def check_neutral_ground_chroma_fastpath():
    """Neutral grass skips shrub chroma math without changing the color model."""
    shader = (FOLIAGE / "CustomFunctions/PseudoSubsurface.hlsl").read_text()
    start = shader.index("void AarisDetailGround_half")
    end = shader.index("\n}\n", start)
    detail = shader[start:end]
    branch = "UNITY_BRANCH if (Profile.x > 0.0h)"
    assert branch in detail
    assert detail.index(branch) < detail.index("saturate(InstanceSeed)")
    assert "half3 localColor = LeafColor * Profile.w;" in detail
    assert "half profileStrength = saturate(Profile.x);" in detail
    assert "half siteLuma = dot(terrainColor, half3(0.25h, 0.55h, 0.20h));" in detail
    assert "half siteWarmth = terrainColor.r - terrainColor.b;" in detail
    assert "macroTone * half3(0.055h, 0.045h, -0.030h)" in detail

    def saturate(value):
        return max(0.0, min(1.0, value))

    # The new branch is algebraically identical for every profile value:
    # non-positive profiles used to multiply by zero variation, positive
    # profiles execute the exact original expression.
    for profile in (-0.25, 0.0, 0.0001, 0.35, 0.92, 1.0, 1.4):
        for seed in (-0.2, 0.0, 0.25, 0.5, 0.9, 1.0, 1.2):
            old = (saturate(seed) - 0.5) * saturate(profile)
            new = ((saturate(seed) - 0.5) * saturate(profile)
                   if profile > 0.0 else 0.0)
            assert abs(old - new) < 1e-12


def check_ground_detail_mips():
    """Keep imported alpha mip coverage at the authored terrain-detail cutoff."""
    textures = TREE.parent / "Details/Textures"
    cutoffs = {
        "Bush_A": "0.482",
        "Bush_Dry": "0.5",
        "Fern": "0.75",
        "Grass_A": "0.415",
        "Grass_C": "0.437",
        "Heathe": "0.777",
        "Shrub": "0.5",
    }
    for name, cutoff in cutoffs.items():
        metadata = (textures / f"{name}_BaseColor.tif.meta").read_text()
        assert "    enableMipMap: 1\n" in metadata, name
        assert "    mipMapsPreserveCoverage: 1\n" in metadata, name
        assert f"    alphaTestReferenceValue: {cutoff}\n" in metadata, name
    for name in ("Grass_A", "Grass_C", "Grass_Dry"):
        metadata = (textures / f"{name}_BaseColor.tif.meta").read_text()
        assert "    filterMode: 2\n" in metadata, name
        assert "    enableMipMap: 1\n" in metadata, name


def check_grass_lighting():
    """Both sides must stay out of the lower hemisphere without tinting straw."""
    frame = (FOLIAGE / "CustomFunctions/AarisFoliageCanopy.hlsl").read_text()
    detail = (FOLIAGE / "CustomFunctions/PseudoSubsurface.hlsl").read_text()
    assert "blade.y = abs(blade.y) + 1.05;" in frame
    blade = frame.split("blade.y = abs(blade.y)", 1)[1]
    assert "NormalOS = normalize(blade);" in blade
    assert "TangentOS = AarisCanopyTangentOS(OriginalTangentOS, NormalOS);" in blade
    assert "Height01 = saturate(Height01 * 1.9h);" in detail
    assert detail.index("Height01 * 1.9h") < detail.index("half contact =")
    assert "0.94h + 18.0h * (localColor.g - localColor.r)" in detail
    assert "live * half3(-0.24h, 0.42h, 0.16h)" in detail
    for i in range(-1000, 1001):
        y = i / 1000
        up = abs(y) + 1.05
        assert .72 < up / math.sqrt(1 - y*y + up*up) <= 1
    # A tip on the shortest prefab clears the ground tint, a root stays pinned.
    def root_contact(height):
        return max(0, min(1, 1 - 2 * min(1, 1.9 * height)))

    assert root_contact(0) == 1 and root_contact(.26) < .02
    for r, g in ((.09, .09), (.08, .09), (.085, .08)):
        weight = max(0, min(1, .94 + 18 * (g - r)))
        assert g * (1 + .42 * weight) > r * (1 - .24 * weight)
    assert max(0, .94 + 18 * (.08 - .15)) == 0


def check_falling_leaf_coverage():
    """Both passes reject the same unresolved projected area, including end taper."""
    shader = (ROOT / "Assets/Resources/Shaders/AarisLeafMotion.hlsl").read_text()
    assert "ground.w * nearFade * lerp(0.3, 1.0, endFade)" in shader
    assert "abs(UNITY_MATRIX_P._m11) * visibleSize" in shader
    assert "input.positionOS.xy * visibleSize" in shader
    assert "smoothstep(12.0, 24.0, footprintSq * motion.w)" in shader
    assert shader.index("if (resolved <= 0.0)") < shader.index("AarisLeafFrame(launch.xyz")
    sample = shader.split("half4 AarisLeafTexture(", 1)[1].split("return texel;", 1)[0]
    assert sample.count("SAMPLE_TEXTURE2D") == 1
    assert sample.index("texel.a *= input.fade;") < sample.index("clip(texel.a - cutoff);")
    assert "frac(" not in sample and shader.count("AarisLeafTexture(input);") == 2
    for aspect in (.58, .66, .78):
        assert 3**2 * aspect < 12 and 7**2 * aspect >= 24
        assert (7 * .3)**2 * aspect < 12
        areas = [(432 * .195 / (2 * math.tan(math.radians(28)) * d))**2 * aspect
                 for d in range(1, 43)]
        assert areas[9] >= 24 and areas[21] < 12
        assert all(a > b for a, b in zip(areas, areas[1:]))


def check_speedtree_materials():
    leaves = [
        "Pines/Pine_A/Materials/Pine_A.mat",
        "Pines/Pine_B/Materials/Pine_B.mat",
        "Pines/Pine_C/Materials/Pine_C.mat",
        "Pines/Pine_D/Materials/Pine_D.mat",
        "Conifer/Materials/Conifer_Branches.mat",
        "Cypress/Materials/Cypress_Forest_Desktop.mat",
    ]
    bark = [
        "Pines/Pine_A/Materials/Pine_A_Bark.mat",
        "Pines/Pine_B/Materials/Pine_B_Bark.mat",
        "Pines/Pine_C/Materials/Pine_C_Bark.mat",
        "Pines/Pine_D/Materials/Pine_D_Bark.mat",
    ]
    for name in leaves + bark:
        s = (TREE / name).read_text()
        ao = re.search(r"    - _AO_Remap: \{r: ([0-9.]+), g: ([0-9.]+),", s)
        assert ao, name
        lo, hi = map(float, ao.groups())
        assert 0.0 <= lo <= hi <= 1.0, name
        assert "- EFFECT_BUMP" in s, name
        assert "m_EnableInstancingVariants: 1" in s, name
        assert "d353c971ad804ad385b5e3a933e53721" in s, name
    for name in leaves:
        s = (TREE / name).read_text()
        assert "- EFFECT_SUBSURFACE" in s, name



def check_filtered_canopy():
    """Keep colour/depth/shadow coverage and the real mobile LOD bindings aligned."""
    shader = (FOLIAGE / "AarisSpeedTree8Mobile.shader").read_text()
    source = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    init = source.split("void InitializeData(", 1)[1].split("\n}", 1)[0]
    assert "if (geometryType > GEOM_TYPE_FROND)\n        input.color.a *= _AarisLeafCoverage;" in init
    assert source.count("AlphaDiscard(alpha, 0.3333)") == 3
    default = float(re.search(r'_AarisLeafCoverage .* = ([0-9.]+)', shader)[1])
    assert 1.0 <= default <= 1.2
    textures = {re.search(r'(?m)^guid: (\w+)', p.read_text())[1]: p
                for p in TREE.rglob('*.meta') if p.parent.name == "Textures"}

    def main_texture(material):
        return textures[re.search(r'_MainTex:\n        m_Texture: .*guid: (\w+)', material)[1]]

    def coverage(material):
        value = re.search(r"(?m)^    - _AarisLeafCoverage: ([0-9.]+)$", material)
        return float(value[1]) if value else default

    # These profiles are paired with the rendered alpha masks, not the
    # normal, packed or billboard atlases. A single bias thins cypress and
    # closes gaps in the denser pine textures.
    expected_bias = {"Conifer": 1.4, "Cypress_Forest_Desktop": 1.5,
                     "Pine_A": .4, "Pine_B": .4, "Pine_C": .4, "Pine_D": .55}
    count = 0
    for path in TREE.rglob("*_Distant.mat"):
        far = path.read_text()
        if "- EFFECT_SUBSURFACE" not in far:
            continue
        count += 1
        near = path.with_name(path.name.replace("_Distant.mat", ".mat")).read_text()
        assert "- EFFECT_BUMP" in near and "_NormalMapKwToggle: 1" in near, path
        assert "- EFFECT_BUMP" not in far and "_NormalMapKwToggle: 0" in far, path
        assert main_texture(near) == main_texture(far), path
        meta = main_texture(near).read_text()
        assert "filterMode: 2" in meta and "mipMapsPreserveCoverage: 1" in meta, path
        assert coverage(near) == coverage(far), path
        bias = float(re.search(r"mipBias: ([-0-9.]+)", meta)[1])
        assert bias == expected_bias.pop(main_texture(near).name.split("_Color.")[0]), path
        if path.name.startswith(("Conifer_", "Cypress_")):
            assert default < coverage(near) <= 1.7, path
        else:
            assert coverage(near) == default, path
    assert count == 6 and not expected_bias

    # The six distant cards have their own colour/alpha atlases. Keep
    # coverage on, and avoid merging the fine gaps in the denser pines.
    atlas_bias = {"Conifer": 1.8, "Cypress_Forest_Desktop": 1.8,
                  "Pine_A": 1.8, "Pine_B": 1.2, "Pine_C": 1.2, "Pine_D": 1.8}
    for path in TREE.rglob("*_Billboard.mat"):
        atlas = main_texture(path.read_text())
        assert "_Billboard_Color." in atlas.name
        meta = atlas.read_text()
        assert "enableMipMap: 1" in meta and "filterMode: 2" in meta, atlas
        assert "mipMapsPreserveCoverage: 1" in meta and "alphaTestReferenceValue: 0.5" in meta, atlas
        bias = float(re.search(r"mipBias: ([-0-9.]+)", meta)[1])
        assert bias == atlas_bias.pop(path.stem.removesuffix("_Billboard")), atlas
    assert not atlas_bias
    assert len(re.findall(r"float2 uv\s+: TEXCOORD0;", source)) == 3
    assert source.count("float2 uv = input.") == 3
    assert "half2 uv" not in source
    # Distant 3D leaves avoid a packed texture lookup. Keep the authored
    # vertex AO and the detailed path for near and billboard materials.
    packed = source.split("    // extra\n", 1)[1].split("#else", 1)[0]
    cheap, detailed = packed.split("#elif defined(EFFECT_EXTRA_TEX)")
    for term in ("defined(EFFECT_SUBSURFACE)", "!defined(EFFECT_BUMP)",
                 "!defined(EFFECT_BILLBOARD)", "0.93h * input.interpolated.color.r"):
        assert term in cheap
    assert "tex2D(" not in cheap and "tex2D(_ExtraTex, uv)" in detailed
    assert "defined(EFFECT_BILLBOARD) || (defined(EFFECT_SUBSURFACE) && !defined(EFFECT_BUMP))" in shader
    fade = source.split("float viewDot =", 1)[1].split("// adjust lighting on billboards", 1)[0]
    assert fade.index("if (viewDot < 0.3333)") < fade.index("return;") < fade.index("AarisFarCrown(")


def check_tree_graph_illusions():
    """Validate root contact and stable instance tint without disturbing emission."""
    for file_name, func_name, expected_outputs in (
        ("SpeedTreeURP_Bark.shadergraph", "AarisBarkRootIllusion",
         {"SurfaceDescription.BaseColor", "SurfaceDescription.Occlusion"}),
        ("SpeedTreeURP_Branch.shadergraph", "AarisLeafIllusion",
         {"SurfaceDescription.BaseColor"}),
    ):
        source = (FOLIAGE / file_name).read_text().strip()
        blocks = [json.loads(chunk) for chunk in re.split(r"\n\s*\n(?=\{)", source)]
        nodes = {b["m_ObjectId"]: b for b in blocks if "m_ObjectId" in b}
        assert len(nodes) == len(blocks)
        root = blocks[0]
        matches = [b for b in blocks if b.get("m_FunctionName") == func_name]
        assert len(matches) == 1
        fn = matches[0]
        assert fn["m_Precision"] == 1  # World coordinates must stay float.
        body = fn["m_FunctionBody"]
        assert not any(x in body for x in ("pow(", "acos(", "GetMainLight(", "SAMPLE_TEXTURE", "floor("))
        if func_name == "AarisLeafIllusion":
            assert "PivotWS.xz" in body and "skyTint" in body
        else:
            assert "WorldPos.y - PivotWS.y" in body and "OriginalAO" in body
        used_inputs = set()
        outputs = set()
        for e in root["m_Edges"]:
            src, dst = e["m_OutputSlot"], e["m_InputSlot"]
            for slot in (src, dst):
                n = nodes[slot["m_Node"]["m_Id"]]
                assert any(nodes[s["m_Id"]]["m_Id"] == slot["m_SlotId"] for s in n["m_Slots"])
            key = (dst["m_Node"]["m_Id"], dst["m_SlotId"])
            assert key not in used_inputs
            used_inputs.add(key)
            if src["m_Node"]["m_Id"] == fn["m_ObjectId"]:
                outputs.add(nodes[dst["m_Node"]["m_Id"]]["m_Name"])
        assert outputs == expected_outputs
        # These additions cannot replace existing leaf transmission/emission.
        assert all(nodes[e["m_OutputSlot"]["m_Node"]["m_Id"]].get("m_FunctionName") != func_name
                   for e in root["m_Edges"]
                   if nodes[e["m_InputSlot"]["m_Node"]["m_Id"]].get("m_Name") == "SurfaceDescription.Emission")


def check_custom_speedtree_shader():
    shader = (FOLIAGE / "AarisSpeedTree8Mobile.shader").read_text()
    source = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    meta = (FOLIAGE / "AarisSpeedTree8Mobile.shader.meta").read_text()
    assert "guid: d353c971ad804ad385b5e3a933e53721" in meta
    assert 'Shader "Aaris/Nature/SpeedTree8Mobile"' in shader
    assert '#pragma multi_compile_instancing' in shader
    # Leaf and bark data share a varying that must be written with the same
    # keyword state in the vertex shader as in the fragment shader.
    for keyword, count in (("EFFECT_HUE_VARIATION", 2), ("EFFECT_SUBSURFACE", 3)):
        assert shader.count("#pragma shader_feature_local " + keyword) == count
        assert "#pragma shader_feature_local_fragment " + keyword not in shader
    assert '#include "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl"' in shader
    assert "UNITY_SETUP_INSTANCE_ID" in source
    assert "float3 treePos" in source and "hueVariationAmount" in source
    assert "half rootContact" in source and "occlusion *= 1.0h - 0.20h * rootContact" in source
    assert "half3 hemiTint" in source and "half transmit" in source
    assert "Light mainLight = GetMainLight(inputData, shadowMask, aoFactor);" in source
    assert "light.shadowAttenuation" in source
    assert "AarisLeafSun(inputData.normalWS, inputData.viewDirectionWS, mainLight, surfaceData.occlusion, coverage)" in source
    assert "AarisLeafSky(inputData.normalWS, inputData.bakedGI, aoFactor.indirectAmbientOcclusion)" in source
    assert "MainLightRealtimeShadow(" not in source
    assert "SampleNormal" in source and source.count("normalTs = AarisBarkRelief(normalTs, rootContact)") == 2
    assert "output.color.b = AarisBarkRootContact(barkHeightWS);" in source
    assert "half rootContact = AarisBarkRootContact(AarisBarkRestHeightWS(input.vertex.xyz));" in source
    assert "output.color.b = rootContact;" in source
    assert "output.color.r *= barkAO;" in source
    assert "smoothness *= 0.80h - 0.12h * rootContact" in source
    assert "half3 warmSunTint" in source and "half hemiStrength = 0.17h + 0.07h * up;" in source
    assert "saturate(occlusion)" in source
    assert source.count("half rootContact = saturate(input.interpolated.color.b);") == 2
    assert "leafDetail * 0.173h" in source
    assert "canopy.b += .084h * canopy.g;" in source
    assert "olive = saturate(8.0h * (albedo.r - 0.8h * albedo.g))" in source
    assert "olive * half3(-.14h, .09h, .04h)" in source
    assert source.count("normalTs.z *= 0.8h;") == 2  # forward and depth normals
    assert "albedo = lerp(albedo, canopy, foliage);" in source
    assert "hueVariationAmount * 0.62 + AarisForestMacroTone(treePivotXZ) * 0.38" in source
    assert "float2 treePivotXZ = float2(UNITY_MATRIX_M[0].w, UNITY_MATRIX_M[2].w)" in source
    assert "float3 leafAnchorOS = float3(input.texcoord1.zw, input.texcoord2.w)" in source
    assert "leafSeed = frac(seed + dot(leafAnchorOS" in source
    assert "TransformObjectToWorld(leafAnchorOS).xz" not in source
    assert "half leafDetail = input.interpolated.color.b - 0.5h" in source
    assert source.count("AlphaDiscard(alpha, 0.3333)") == 3
    assert not any(term in source for term in ("Raycast(", "Physics.", "ComputeBuffer", "MaterialPropertyBlock"))


def check_tree_indirect_light_and_facing():
    source = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    assert "return occlusion + bounce * cavity * cavity;" in source
    assert "half cavity = 1.0h - occlusion;" in source
    assert "AarisTreeIndirectVisibility(occlusion, 0.26h)" in source
    assert "AarisTreeIndirectVisibility(occlusion, 0.18h - 0.12h * rootContact)" in source
    # Preserve the direct sun lobe and let URP take the min with screen AO.
    assert "AarisLeafIndirectVisibility(surfaceData.occlusion)" in source
    assert source.index("half3 transmittedSun = AarisLeafSun") < source.index(
        "occlusion = AarisLeafIndirectVisibility(occlusion);")
    for bounce in (0.06, 0.18, 0.26):
        prior = -1.0
        for i in range(1025):
            ao = i / 1024
            visibility = ao + bounce * (1 - ao) ** 2
            assert prior < visibility <= 1 and visibility >= ao
            if ao >= 0.9:
                assert visibility - ao < 0.0027
            prior = visibility
        assert prior == 1.0

    # For a centred upright tree, a local card facing the viewer must still
    # face it after any terrain yaw or horizontal scale. Check both the atlas
    # normal and fade inputs. A second forward rotation fails at 90 degrees.
    assert "IsPerspectiveProjection() ? toCameraWS : -GetViewForwardDir()" in source
    assert "AarisUnitOr(TransformWorldToObjectDir(viewRayWS, false)" in source
    assert "float viewDot = dot(cameraDir, input.normal);" in source
    checks = 0
    for tile in (ROOT / "Docs/TerrainInstances").glob("Terrain_*.jsonl"):
        for row in tile.read_text().splitlines():
            tree = json.loads(row)
            if tree["category"] != "tree":
                continue
            yaw, width = math.radians(tree["yaw_degrees"]), tree["width_scale"]
            s, c = math.sin(yaw), math.cos(yaw)
            for angle in range(0, 360, 15):
                x, z = math.sin(math.radians(angle)), math.cos(math.radians(angle))
                wx, wz = c * x + s * z, -s * x + c * z
                ox, oz = (c * wx - s * wz) / width, (s * wx + c * wz) / width
                assert math.isclose((ox * x + oz * z) / math.hypot(ox, oz), 1.0)
                checks += 1
    assert checks > 0
    print(f"Billboard yaw and scale checks passed: {checks}")


def check_billboard_card_overdraw():
    source = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    fade = source[source.index("float viewDot ="):source.index("// adjust lighting on billboards")]
    assert fade.index("viewDot = topDown ? viewDot : saturate(viewDot);") < fade.index("viewDot *= viewDot;")
    assert fade.count("viewDot *= viewDot;") == 2
    assert "float verticalSq = cameraDir.y * cameraDir.y;" in fade
    fade_line = "float sideFade = saturate(4.0 * (viewDot + verticalSq) - 2.0);"
    assert fade.index("viewDot *= viewDot;") < fade.index(fade_line) < fade.rindex("viewDot *= viewDot;")
    assert "float aligned = saturate(4.0 * (viewDot - 0.5 * (1.0 - verticalSq)));" in fade
    assert "float elevation = saturate(5.0 * (verticalSq - 0.0625));" in fade
    assert "float overlap = aligned * elevation;" in fade
    assert "float redundant = saturate((0.83 * (1.0 - verticalSq) - viewDot) * 8.0);" in fade
    assert "viewDot *= topDown ? 1.0 : 1.0 - redundant * (1.0 - elevation);" in fade
    assert fade.index("float overlap =") < fade.rindex("viewDot *= viewDot;")
    assert "float capFade = saturate(4.0 * verticalSq);" in fade
    assert "viewDot += topDown ? 0.38 * capFade : 0.18 * sideFade + 0.31 * overlap;" in fade
    assert "if (viewDot < 0.3333)" in fade
    # All six SpeedTree atlases have eight horizontal directions and one cap.
    # A signed -1 used to produce the same opacity as +1 after two squares.
    # Check transitions and panning. A stationary eye turning in place must
    # not light a second set of cards at the edge of a perspective view.
    # With parallel rays the same assertion applies to moving the camera.
    def coverage(angle, elevation, trim=True):
        result = []
        vertical = math.sin(math.radians(elevation))
        horizontal = math.cos(math.radians(elevation))
        # At eye level every retained dominant card and its seam keep
        # their original alpha. At steeper angles support both neighbours
        # without reintroducing a third side card or the opposite face.
        for normal in range(0, 360, 45):
            alignment = math.cos(math.radians(angle - normal))
            raw = horizontal * alignment
            side = min(1, max(0, 4 * (max(raw, 0) ** 2 + vertical ** 2) - 2))
            aligned = min(1, max(0, 4 * (max(raw, 0) ** 2 - .5 * (1 - vertical**2))))
            overlap = aligned * min(1, max(0, 5 * (vertical**2 - .0625)))
            alpha = max(0, raw) ** 4 + .18 * side + .31 * overlap
            if trim:
                redundant = min(1, max(0, (.83 * (1 - vertical**2) - max(raw, 0)**2) * 8))
                alpha *= 1 - redundant * (1 - min(1, max(0, 5 * (vertical**2 - .0625))))
            alpha = min(1, alpha)
            if alignment >= math.cos(math.radians(22.5)) - 1e-6:
                original = min(1, raw ** 4 + .18)
                assert alpha >= original
                if abs(elevation) <= 14:
                    assert alpha == original
                if 24 <= abs(elevation) <= 36:
                    assert alpha > .71
            if alignment <= math.cos(math.radians(45)):
                assert overlap < 1e-6
            if raw <= 0:
                assert alpha < .3333
            result.append(alpha)
        return result

    masks = [coverage(i / 2, 0) for i in range(720)]
    baseline = sum(a >= .3333 for i in range(720) for a in coverage(i / 2, 0, False))
    kept = sum(a >= .3333 for mask in masks for a in mask)
    assert kept < .8 * baseline
    print(f"Billboard side cards across 720 eye-level bearings: {baseline} -> {kept}")
    for i in range(8):
        seam = coverage(i * 45 + 22.5, 0)
        assert sum(a > .9 for a in seam) == 2
    old_count = new_count = 0
    for half_degree in range(720):
        lobes = masks[half_degree]
        assert max(lobes) > .90
        assert 1 <= sum(alpha >= .3333 for alpha in lobes) <= 2
        assert all(min(lobes[i], lobes[i + 4]) < .3333 for i in range(4))
        for elevation in range(-90, 91, 3):
            elevated = coverage(half_degree / 2, elevation)
            vertical_sq = math.sin(math.radians(elevation)) ** 2
            cap = vertical_sq ** 2 + .38 * min(1, 4 * vertical_sq)
            if abs(elevation) <= 24:
                assert cap < .3333
            if abs(elevation) >= 30:
                assert math.isclose(cap, vertical_sq ** 2 + .38)
            assert sum(alpha >= .3333 for alpha in elevated) <= 2
            assert max(max(elevated), cap) > .45
        for offset in (-45, 0, 45):
            parallel = masks[(half_degree + 2 * offset) % 720]
            old_count += sum(max(a, b) >= .3333 for a, b in zip(lobes, parallel))
            new_count += sum(a >= .3333 for a in lobes)
    assert new_count < old_count


def leaf_lobe(ndl, ndv=None, view_back=0.0, coverage=1.0):
    back = max(0.0, min(1.0, 0.5 - 0.5 * ndl))
    rim = (1.0 - min(1.0, abs(ndl))) ** 2
    sun_edge = 0.047 * rim * (0.35 + 0.65 * back)
    if ndv is None:
        return sun_edge + 0.253 * back ** 2 + 0.008 * back
    view_rim = (1.0 - min(1.0, abs(ndv))) ** 2
    thin_edge = max(0.0, min(1.0, (0.94 - coverage) * 1.65))
    view_lobe = 0.78 + 0.22 * view_back ** 2
    return (sun_edge + 0.33 * back ** 2 * view_lobe
            + 0.048 * max(view_rim, thin_edge) * back * (0.65 + 0.35 * view_back))


def check_speedtree_view_edge_lobe_math():
    """Thin backlit texels get a bounded nudge at the existing cutout threshold."""
    shader = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    assert "half thinEdge = saturate((0.94h - coverage) * 1.65h)" in shader
    assert "AarisForwardLeafPBR(inputData, surfaceData, diffuse.a)" in shader
    assert "max(viewRim * viewRim, thinEdge)" in shader
    for i in range(-100, 101):
        ndl = i * 0.01
        for j in range(-100, 101, 5):
            for view_back in (0.0, 0.25, 0.5, 0.75, 1.0):
                interior = leaf_lobe(ndl, j * 0.01, view_back)
                edge = leaf_lobe(ndl, j * 0.01, view_back, coverage=.3333)
                assert 0.0 <= interior <= edge <= 0.4000001
    assert leaf_lobe(-.7, .8, .9, .35) > leaf_lobe(-.7, .8, .9)
    assert leaf_lobe(-.7, .8, .9, .35) > leaf_lobe(.7, .8, .9, .35)


def check_fastest_leaf_lighting_budget():
    """Distant meshes and billboards share the cheap directional lobe."""
    shader = (FOLIAGE / "AarisSpeedTree8Mobile.shader").read_text()
    source = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    for term in ("half _WindQuality;", "UNITY_BRANCH if (_WindQuality >= 1.5h)",
                 "half transmit = 0.253h * back2 + 0.008h * back;",
                 "#if !defined(EFFECT_BILLBOARD)"):
        assert term in source
    assert "#pragma shader_feature_local_vertex _WINDQUALITY_NONE" in shader
    assert "#pragma shader_feature_local_fragment _WINDQUALITY_FASTEST" not in shader
    assert "#define AARIS_FAR_CANOPY 1" in shader
    # Only the mobile billboard's needle colour is calibrated. Keep every
    # uncalibrated atlas neutral, and classify bark before applying the gain.
    assert '_AarisMobileAtlasGain ("Mobile canopy RGB gain", Vector) = (1,1,1,1)' in shader
    gain = source.index("canopy *= _AarisMobileAtlasGain.rgb;")
    assert source.index("half foliage = saturate(") < gain < source.index("albedo = lerp(albedo, canopy, foliage);")
    assert "#if defined(AARIS_FAR_CANOPY) && defined(EFFECT_BILLBOARD)" in source[gain-320:gain]
    assert source.count("_AarisMobileAtlasGain") == 2
    assert "half3 vertexLight = SampleSH(normalWS);" in source
    far = source.split("#if defined(AARIS_FAR_CANOPY)\n", 1)[1].split("// normal", 1)[0]
    for term in ("GetMainLight(shadow)", "sun.shadowAttenuation", "AarisLeafSun(",
                 "AarisLeafSky(", "AarisLeafTransmissionColor(", "MixFog(lit, fog)"):
        assert term in far
    assert not any(term in far for term in ("SampleNormal(", "tex2D(", "BRDF", "SAMPLE_TEXTURE2D("))
    # Integrate the angular contribution of double-sided leaves. Losing the
    # neutral sky term turns distant pine needles dark saturated green.
    cosines = [(i + .5) / 1024 for i in range(1024)]
    front = sum(2 * u * (1 - u) ** 4 for u in cosines) / len(cosines)
    response = (.04 + .20 * (1 + front) / 2) / (1 + .8 ** 4)
    match = re.search(r"lit \+= _GlossyEnvironmentColor\.rgb \* \(([.0-9]+)h \* indirect\);", far)
    assert match and abs(float(match[1]) - response) < .0001
    assert far.index("_GlossyEnvironmentColor") < far.index("MixFog(lit, fog)")

    names = ("Pines/Pine_A/Materials/Pine_A", "Pines/Pine_B/Materials/Pine_B",
             "Pines/Pine_C/Materials/Pine_C", "Pines/Pine_D/Materials/Pine_D",
             "Conifer/Materials/Conifer_Branches", "Cypress/Materials/Cypress_Forest_Desktop")
    for name in names:
        near = (TREE / (name + ".mat")).read_text()
        far = (TREE / (name + "_Distant.mat")).read_text()
        billboard = (TREE / (name.removesuffix("_Branches") + "_Billboard.mat")).read_text()
        if name == "Pines/Pine_B/Materials/Pine_B":
            tint = re.search(r"_AarisMobileAtlasGain: \{r: ([.0-9]+), g: ([.0-9]+), b: ([.0-9]+), a: 1\}", billboard)
            assert tint and all(0.0 < float(v) <= 1.0 for v in tint.groups())
            assert float(tint[2]) < float(tint[1])
        for quality, material in ((2, near), (1, far), (0, billboard)):
            assert re.search(rf"(?m)^    - _WindQuality: {quality}$", material), name
            assert "- EFFECT_SUBSURFACE" in material and "- EFFECT_HUE_VARIATION" in material
            assert "m_EnableInstancingVariants: 1" in material
        for prop in ("_HueVariationColor", "_SubsurfaceColor", "_SubsurfaceIndirect"):
            pattern = rf"(?m)^    - {prop}: (.+)$"
            assert re.search(pattern, far)[1] == re.search(pattern, billboard)[1], (name, prop)

    for i in range(-100, 101):
        ndl = i * .01
        far = leaf_lobe(ndl)
        near_values = [leaf_lobe(ndl, ndv, view_back)
                       for ndv in (-1., -.5, 0., .5, 1.)
                       for view_back in (0., .25, .5, .75, 1.)]
        assert min(near_values) - 1e-9 <= far <= max(near_values) + 1e-9
        assert 0. <= far <= .4000001


def check_forest_macro_tone_math():
    """Broad world-space colour field stays finite, bounded and wrap-continuous."""
    from math import floor, isfinite

    canopy = (FOLIAGE / "CustomFunctions/AarisFoliageCanopy.hlsl").read_text()
    start = canopy.index("float AarisForestMacroTone(")
    body = canopy[start:canopy.index("\n}\n", start)]
    for term in ("frac(dot(pivotXZ", "0.001953125", "0.001220703",
                 "-0.001464844", "0.001708984", "a * 0.57 + b * 0.43"):
        assert term in body
    assert not any(term in body for term in
                   ("sin(", "cos(", "pow(", "SAMPLE_TEXTURE", "tex2D", "floor("))

    def tri(v):
        f = v - floor(v)
        return 1.0 - abs(f * 2.0 - 1.0)

    def tone(x, z):
        a = tri(x * .001953125 + z * .001220703)
        b = tri(x * -.001464844 + z * .001708984)
        return max(0.0, min(1.0, a * .57 + b * .43))

    samples = [tone(x, z)
               for x in range(-1400, 1401, 37)
               for z in range(-1400, 1401, 53)]
    assert all(isfinite(v) and 0.0 <= v <= 1.0 for v in samples)
    assert max(samples) - min(samples) > 0.75

    eps = 1e-5
    for k in range(-3, 4):
        assert abs(tri(k - eps) - tri(k + eps)) < 5e-5

    deltas = []
    for x, z in ((-900, -700), (-320, 410), (0, 0), (470, -610), (880, 790)):
        deltas.append(abs(tone(x, z) - tone(x + 12, z - 9)))
    assert max(deltas) < 0.08


def check_hue_variation_finite():
    """Dark/black alpha-cutout texels must not introduce NaNs in leaf PBR."""
    from math import isfinite

    shader = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    assert "maxBase /= max(newMaxBase, 0.0001h);" in shader
    assert "maxBase /= newMaxBase;" not in shader
    assert "half newMaxBase = max(shiftedColor.r" in shader
    # Exercise representative pitch-black, nearly black and lit leaf colors.
    hue_rgb = (0.45, 0.55, 0.34)
    for base in ((0.0, 0.0, 0.0), (1e-6, 2e-6, 1e-6),
                 (0.02, 0.05, 0.01), (0.25, 0.43, 0.13)):
        for blend in (0.0, 0.15, 0.50, 1.0):
            shifted = [a * (1 - blend) + b * blend for a, b in zip(base, hue_rgb)]
            max_base = max(base)
            max_shifted = max(shifted)
            correction = 0.5 + 0.5 * max_base / max(max_shifted, 0.0001)
            final = [min(1.0, c * correction) for c in shifted]
            assert all(isfinite(c) and c >= 0.0 for c in final), (base, blend)
            if blend == 0.0 and max_base > 0.0001:
                assert all(abs(a - b) < 1e-7 for a, b in zip(base, final))


def check_mobile_leaf_wind():
    shader = (FOLIAGE / "AarisSpeedTree8Mobile.shader").read_text()
    source = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    grass = (FOLIAGE / "CustomFunctions/AarisGrassPhase.hlsl").read_text()
    # Shadow and depth outputs never consume a view direction. Rejected
    # billboards retain the original pivot clip position before the lighting work.
    depth = source[source.index("struct SpeedTreeVertexDepthOutput"):
                   source.index("struct SpeedTreeDepthNormalFragmentInput")]
    assert "viewDirWS" not in depth
    for signature in ("SpeedTree8Vert(", "SpeedTree8VertDepthNormal("):
        body = source.split(signature, 1)[1].split("\n}", 1)[0]
        reject = body.index("if (input.color.a == 0.0)")
        assert body.index("AarisInitializeLitGeometry(input);") < body.index(
            "#if defined(EFFECT_BILLBOARD)") < reject < body.index("TransformObjectToHClip(input.vertex.xyz)")
        assert reject < body.index("return output;") < body.index("TransformObjectToWorldNormal")
    # The same deformation must run in visible, shadow, selection and depth passes.
    assert shader.count('#include "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl"') == 6
    assert source.count("InitializeData(input, unity_LODFade.x);") == 2
    assert source.count("AarisInitializeLitGeometry(input);") == 2
    start = source.index("void AarisInitializeLitGeometry(")
    lit = source[start:source.index("\n}\n", start)]
    deform = lit.index("InitializeData(input, unity_LODFade.x);")
    assert "defined(_WINDQUALITY_FAST)" in lit[:deform]
    assert "AarisTreeCanopyFrame(input)" in lit[:deform]
    assert "!defined(_WINDQUALITY_FAST)" in lit[deform:]
    assert "AarisTreeCanopyFrame(input)" in lit[deform:]
    # The authored distant 3D materials serialize Fastest, which maps to the
    # shader's default/no-quality-keyword variant. That path must use the
    # cheaper hemispherical canopy frame before any ellipsoid reconstruction;
    # near Fast leaves and billboards keep their existing paths.
    frame_start = source.index("void AarisTreeCanopyFrame(")
    frame = source[frame_start:source.index("\n}\n", frame_start)]
    cheap = frame.index("Fastest is the shader's default wind variant")
    anchor = frame.index("float3 anchor")
    assert cheap < anchor
    for keyword in ("!defined(_WINDQUALITY_NONE)", "!defined(_WINDQUALITY_FAST)",
                    "!defined(_WINDQUALITY_BETTER)", "!defined(_WINDQUALITY_BEST)",
                    "!defined(_WINDQUALITY_PALM)"):
        assert keyword in frame[cheap:anchor]
    assert "lerp(input.normal, float3(0.0, 1.0, 0.0), 0.62)" in frame[cheap:anchor]
    assert "AarisCanopyTangentOS(input.tangent.xyz, input.normal)" in frame[cheap:anchor]
    assert frame.index("AarisVolumeNormalOS", anchor) > anchor
    assert shader.count("#pragma multi_compile_instancing") == 6
    assert "float fieldPhase = AarisLandscapePhase(treePos.xz)" in source
    assert "AarisLandscapeGust(treePos.xz, _Time.y)" in source
    assert "_AarisLandscapeWindClock.w > 0.0 ? _WindDir.xyz : _ST_WindVector.xyz" in source
    assert "AarisLandscapeGust(PivotWS.xz, TimeSeconds)" in grass
    assert "_WindDir.x * _WindDir.x" in grass
    assert "AarisWindPulse(pivot.x, _AarisWindTravel.xy)" in grass
    assert "AarisWindPulse(pivot.y, _AarisWindTravel.zw)" in grass
    assert "_AarisLandscapeWindClock.y" in grass
    # Root silhouette is shared by exactly the same depth and visible pose.
    assert source.count("AarisShapeTreeRoot(input, geometryType);") == 1
    assert source.index("AarisShapeTreeRoot(input, geometryType);") < source.index("float height01 = input.vertex.y")
    assert "root.y >= 0.90" in source and "radius >= 0.65" in source
    assert "float ridge = min(axisDistance.x, axisDistance.y) * invRadius" in source
    assert "root.y -= 0.092 * contact * shaft" in source
    assert "0.078 * invRadius" in source
    # Leaf pitch must reach the same positions in color, depth, and shadows.
    after_root = source[source.index("AarisShapeTreeRoot(input, geometryType);"):]
    before_facing = after_root[:after_root.index("// leaf facing")]
    assert "geometryType > GEOM_TYPE_FROND && geometryType < GEOM_TYPE_FACINGLEAF" in before_facing
    assert "AarisPitchLeafCard(input, leafTwo);" in before_facing
    assert "EFFECT_SUBSURFACE" not in before_facing
    mobile = re.search(r"#if defined\(SHADER_API_MOBILE\)([^#]+)#else", source)[1]
    assert "fullSwayDistanceSq = 60.0 * 60.0" in mobile
    assert "endSwayDistanceSq = 85.0 * 85.0" in mobile
    distance_test = re.search(r"if \(distanceSq (?:<|>=) endSwayDistanceSq\)", source)
    assert distance_test and distance_test.start() < source.index("AarisLandscapeGust(treePos.xz")
    start = source.index("float2 AarisFastLeafWind(")
    wind = source[start:source.index("\n}\n", start)]
    assert wind.index("float2 response = float2(0.0, 0.0);") < wind.index("distanceSq < endFlutterDistanceSq")
    assert wind.index("distanceSq < endFlutterDistanceSq") < wind.index("AarisSmoothWindWave")
    start = source.index("void AarisBendLeafSpray(")
    spray = source[start:source.index("\n}\n", start)]
    assert "float3 windOS" in spray and "dot(anchorOS," in wind
    assert wind.count("return ") == 1 and "return response;" in wind
    assert wind.index("response = float2(angle, twist);") < wind.index("return response;")
    assert "AarisFastLeafWind(weight, anchorOS, leafTwo, distanceSq, gust," in spray
    assert "float weight = saturate(input.texcoord3.x)" in spray
    assert spray.index("distanceSq >= endSpraySq") < spray.index("AarisSmoothWindWave")
    assert "float reach = weight * (2.0 - weight)" in spray
    assert "cycle + fieldPhase * 0.23" in spray
    assert "angle = clamp(angle, -0.18, 0.18)" in spray
    assert "angle += flutter.x * (0.72 - 0.12 * spring)" in spray
    assert "twist += flutter.y;" in spray
    assert spray.count("AarisSmoothWindWave") == 1
    assert "leafCycle + dot(anchorOS" in wind and "fieldPhase * 1.618" in wind
    assert "- 0.24 * saturate(anchorOS.y * AarisWindInverseHeight())" in wind
    assert "weight += 0.65 * fade * weight * (1.0 - weight)" in wind
    assert "float shoulder = flutter * (1.0 - abs(flutter));" in wind
    assert "0.23 + 0.77 * flutter + 0.05 * shoulder" in wind
    assert "float twist = (leafTwo ? -1.0 : 1.0) *" in wind
    assert "angle * 0.11 + bend * gust * shoulder * 0.035" in wind
    assert "rotation += windOS * twist;" in spray
    assert wind.count("AarisSmoothWindWave") == 1
    assert "_ST_WindLeaf1Ripple.x" not in wind and "_ST_WindLeaf2Ripple.x" not in wind
    assert "cross(rotation, positionOS - anchorOS)" in spray
    assert "tilt + 0.5 * cross(rotation, tilt)" in spray
    assert spray.index("input.texcoord3.x <= 0.0") < spray.index("AarisSmoothWindWave")
    # Worst-case tip perpendicular to the hinge. First-order motion stretches
    # the card, the second-order rotation retains length to within 0.02%.
    for i in range(-180, 181):
        bend = i / 1000.0
        angle2 = bend * bend + .04 ** 2
        corrected = ((1 - .5 * angle2) ** 2 + angle2) ** .5
        assert abs(corrected - 1) < .0002
    assert "cross(rotation, input.normal)" in spray and "cross(rotation, input.tangent.xyz)" in spray
    start = source.index("void AarisCoherentTreeSway(")
    sway = source[start:source.index("\n}\n", start)]
    assert "inverseHeight <= 0.00001" in sway
    assert "float inverseHeight = AarisWindInverseHeight();" in sway
    assert "float height01 = input.vertex.y * AarisWindInverseHeight();" in source
    assert "_ST_WindGlobal.z > 0.00001 ? _ST_WindGlobal.z : _AarisInverseTreeHeight" in source
    assert shader.count("shader_feature_local_vertex _WINDQUALITY_NONE _ _WINDQUALITY_FAST ") == 6
    assert "(height01 - 0.15) * (1.0 / 0.85)" in sway and "h <= 0.0" in sway
    assert "h2 * h * (4.0 - 3.0 * h) / inverseHeight" in sway
    assert "0.002 + 0.0135 * gust + 0.013 * localWave" in sway
    assert "0.006 * (2.0 * localWave - 1.0) * (1.0 - gust)" in sway
    assert "0.62 + 0.38 * gust" in source
    assert "clamp(abs(rippleAmplitude) * 5.0, 0.12, 0.18)" in wind
    assert "AarisSmoothWindWave(phase - h * 0.16)" in sway
    assert "h2 * (1.0 - h)" in sway
    assert "(h2 * h2 * h) * (0.2 - h / 3.0 + h2 / 7.0) / inverseHeight" in sway
    assert "positionOS.y -= shrink + dot(positionOS.xz, slope)" in sway
    assert "AarisCoherentTreeSway(input, windyPosition, rotatedWindVector, height01," in source
    shock = (FOLIAGE / "CustomFunctions/AarisFoliageShock.hlsl").read_text()
    assert "height01 <= 0.15" in shock
    assert "smoothstep(0.15, 0.65, height01)" in shock
    assert "AarisBendLeafSpray(input, windyPosition, rotatedWindVector, leafTwo," in source
    for body in (wind, spray, sway, grass):
        assert not any(operation in body for operation in
                       ("SAMPLE_TEXTURE", "tex2D", "sin(", "cos(", "pow(", "Raycast("))
    # The more expensive native options remain available for other authored
    # assets, but every actual 3D forest material uses only Fast/Fastest.
    all_materials = sorted(TREE.rglob("*.mat"))
    assert len(all_materials) == 28
    for material in all_materials:
        text = material.read_text()
        keywords = text.split("m_ValidKeywords:", 1)[1].split("m_InvalidKeywords:", 1)[0]
        if material.stem.endswith("Billboard"):
            assert "d353c971ad804ad385b5e3a933e53721" in text
            assert "_WINDQUALITY_NONE" in keywords
            prefab, = material.parent.parent.glob("*.prefab")
            height = float(re.search(r"(?m)^  m_Size: ([0-9.]+)$", prefab.read_text())[1])
            inverse, = re.findall(r"(?m)^    - _AarisInverseTreeHeight: ([0-9.]+)$", text)
            assert abs(height * float(inverse) - 1.0) < 1e-6, material
        else:
            assert "d353c971ad804ad385b5e3a933e53721" in text
            assert not re.search(r"_WINDQUALITY_(BETTER|BEST|PALM|NONE)\b", keywords)
            assert re.search(r"(?m)^    - _WindQuality: [12]$", text)
            prefab, = [p for folder in (material.parent, material.parent.parent)
                       for p in folder.glob("*.prefab")]
            height = float(re.search(r"(?m)^  m_Size: ([0-9.]+)$", prefab.read_text())[1])
            inverse, = re.findall(r"(?m)^    - _AarisInverseTreeHeight: ([0-9.]+)$", text)
            assert abs(height * float(inverse) - 1.0) < 1e-6, material
            assert "m_EnableInstancingVariants: 1" in text


def check_continuous_wind_math():
    """Numerical source-model checks; not a measured GPU frametime test."""
    from math import floor, isfinite, sqrt
    from struct import pack, unpack

    def clamp01(x):
        return max(0.0, min(1.0, x))

    def smooth(x):
        return x * x * (3.0 - 2.0 * x)

    def wave(phase):
        return smooth(1.0 - abs(2.0 * (phase - floor(phase)) - 1.0))

    def frac(v):
        return v - floor(v)

    def pulse(coordinate, travelled):
        local = frac(travelled) - coordinate * .02
        phase = frac(local)
        if phase < .14 or phase >= .74:
            return 0.0
        slot = (floor(travelled) + floor(local)) % 4096
        seed = frac((slot * 1597 + 3571) / 4096)
        if seed < .125:
            return 0.0
        onset = .14 + .22 * frac(seed * 19)
        life = (phase - onset) * (.86 + .28 * frac(seed * 53))
        pulse = clamp01(min(life * 12.5, 1.60 - life * 5))
        return smooth(pulse) * (.46 + .54 * seed)

    def gust(x, z, travel_x, travel_z, heading_x):
        weight_x = heading_x * heading_x
        return weight_x * pulse(x, travel_x) + (1.0 - weight_x) * pulse(z, travel_z)

    def fade(distance, full, end):
        return smooth(clamp01((end * end - distance * distance) /
                              (end * end - full * full)))

    # No velocity cusp at the wrap or top of the cheap triangular wave.
    for p in (0.0, 0.5, 1.0, -1.0):
        assert abs(wave(p - 1e-5) - wave(p)) < 1e-8
        assert abs(wave(p + 1e-5) - wave(p)) < 1e-8
    # A front advances 15 m in .3 slots on either fixed axis. A diagonal
    # heading blends both waves without altering their integrated histories.
    for travel in (-3.713, -.1, 0.2, .4, 23.3, 4095.9, 4096.1):
        for position in (-130, 42, 819.7):
            sample = pulse(position, travel)
            assert abs(sample - pulse(position + 15, travel + .3)) < 1e-10
            assert abs(sample - pulse(position, travel + 4096)) < 1e-10
        expected = gust(42, -130, travel, travel + .371, .6)
        assert abs(expected - gust(57, -115, travel + .3, travel + .671, .6)) < 1e-10
    for slot in range(-50, 4096):
        # Endpoints have a calm neighbourhood, including across the wrap.
        assert pulse(0, slot + .0001) == pulse(0, slot - .0001) == 0.0
    samples = [pulse(0, step / 100.0) for step in range(24000)]
    assert .60 < samples.count(0) / len(samples) < .82
    assert max(samples) > .9
    assert any(abs(pulse(0, t) - pulse(27.7778, t)) > .3
               for t in (.31, .42, 1.24, 2.64, 3.42))
    # Identical leaf anchors on two separate painted instances should
    # retain distinct ripple phases instead of swaying as synchronized clones.
    assert abs(wave(.173 + (25 * .011 + 30 * .035) * 1.618) -
               wave(.173 + (31 * .011 + 32 * .035) * 1.618)) > 0.05
    # Follow the live shader's squared-distance envelope. Branch movement
    # retains its independent, longer band after the leaf tips quiet down.
    passes = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    motion = passes.split("float2 AarisFastLeafWind(", 1)[1].split("\n}", 1)[0]

    def bound(which):
        match = re.search(rf"{which}FlutterDistanceSq = ([0-9.]+) \* ([0-9.]+);", motion)
        assert match and match[1] == match[2]
        return float(match[1])

    start, stop = bound("full"), bound("end")
    assert "fade *= fade;" in motion and "if (distanceSq < endFlutterDistanceSq)" in motion
    flutter = [fade(distance, start, stop) ** 2 for distance in (8, 20, 25, 30, 35)]
    assert flutter[0] == 1 and 0.25 <= flutter[1] < 0.65
    assert 0.03 <= flutter[2] <= 0.2 and flutter[3] < 0.01 and flutter[4] == 0
    # The common bough survives the 3D wind tier change without
    # bringing back high-frequency tip movement. Limit the deformation
    # at every hinge and check continuity when the crown clock wraps.
    spray = passes.split("void AarisBendLeafSpray(", 1)[1].split("\n}", 1)[0]
    assert "const float endSpraySq = 44.0 * 44.0;" in spray
    assert "AarisWindDistanceFade(distanceSq, 18.0 * 18.0, endSpraySq)" in spray
    assert "reach * envelope * gust" in spray and "0.020 + 0.070 * spring" in spray
    assert "offset * (0.14 / (1.0 + dot(offset, offset)))" in passes
    for i in range(501):
        r = i * .01
        assert 0 <= .14 * r / (1 + r*r) <= .070001
    for distance in (8, 20, 25, 30, 44, 55):
        gate = fade(distance, 18, 44)
        for weight in (0, .115, .5, 1):
            arc = [weight * (2 - weight) * gate * (.020 + .070 *
                   (2 * wave(frac(i / 100) - .263) - 1)) for i in range(101)]
            assert abs(arc[0] - arc[-1]) < 1e-7
            assert max(abs(a-b) for a, b in zip(arc, arc[1:])) < .0103
            if weight == 0 or distance >= 44:
                assert all(a == 0 for a in arc)
            elif distance <= 30:
                assert max(arc) - min(arc) > .019
    for full, end in ((start, stop), (18, 44), (35, 75), (60, 85), (85, 150)):
        samples = [fade(x / 10.0, full, end) for x in range(0, 1800)]
        assert all(a >= b for a, b in zip(samples, samples[1:]))
        assert fade(full, full, end) == 1.0 and fade(end, full, end) == 0.0
        assert fade(end - 0.001, full, end) < 1e-7

    def fp32(x):
        return unpack("f", pack("f", x))[0]

    # 30/45/60/90fps, near both island ends, and after a long session.
    # Float32 clock/phase must continue advancing; no half-time quantization.
    for fps in (30, 45, 60, 90):
        for elapsed in (0.0, 1800.0, 7200.0):
            for x, z in ((-1000.0, -1000.0), (1000.0, 1000.0), (0.0, 0.0)):
                ang = []
                for i in range(fps * 3):
                    t = elapsed + i / fps
                    gust_gain = 0.62 + 0.38 * gust(x, z, .371 + t * .06, t * .08, .6)
                    leaf_phase = fp32(frac(t * 1.04)) + .173 + (x * .011 + z * .035) * 1.618 - .24 * .75
                    flutter = 2.0 * wave(fp32(leaf_phase)) - 1.0
                    shoulder = flutter * (1.0 - abs(flutter))
                    ang.append(0.18 * gust_gain * (0.23 + 0.77 * flutter + 0.05 * shoulder))
                assert all(isfinite(a) and abs(a) <= 0.18 for a in ang)
                assert len(set(ang)) > fps
                # Analytic bound: |wave'| <= 3 cycles^-1, including the
                # slow gust envelope. A 30fps frame cannot flip the leaf.
                assert max(abs(a - b) for a, b in zip(ang, ang[1:])) < 1.0 / fps + 0.0005

    # Quiet leaves retain a small flutter and follow a bounded rotation.
    assert .074 <= .12 * .62 * (0.23 + 0.77) <= .075
    assert .18 * .62 * (0.23 + 0.77) <= .112
    for fade_gain in (0., .25, .5, .75, 1.):
        tips = [(w + .65 * fade_gain * w * (1 - w)) * fade_gain
                for w in (i / 100 for i in range(101))]
        assert tips[0] == 0 and tips[-1] == fade_gain
        assert all(a <= b for a, b in zip(tips, tips[1:]))
    assert tips[50] > .65
    cpu = (ROOT / "Assets/AarisWorld/Scripts/AarisLandscapeWind.cs").read_text()
    assert "float gust = Sample(root);" in cpu
    assert "0.002f + 0.0135f * gust + 0.013f * wave" in cpu
    assert "0.006f * (2f * wave - 1f) * (1f - gust)" in cpu
    assert .18 * (0.23 + 0.77) <= .18000001

    def neutral_axis(height01, gust_gain, phase, strength):
        h = clamp01((height01 - .15) / .85)
        local_wave = wave(phase - h * .16)
        sway = strength * (.002 + .0135 * gust_gain + .013 * local_wave +
                           .006 * (2 * local_wave - 1) * (1 - gust_gain))
        side = .18 * (2.0 * local_wave - 1.0)
        bend = sway * h ** 3 * (4.0 - 3.0 * h)
        shortening = (1.0 + side * side) * (72.0 / .85) * sway * sway * h ** 5 * (
            .2 - h / 3.0 + h * h / 7.0)
        return bend, height01 - shortening, side * bend

    # Sample the deformed neutral axis from root to crown. The curve remains
    # near unit length while its vertical projection shortens under sway.
    cases = 0
    maximum_arc_error = 0.0
    for gust_gain in (0.0, .3, .7, 1.0):
        for phase in (0.0, .25, .5, .75, .999999):
            for strength in (0.0, .6, 1.0, 1.35):
                for height01 in (0.0, .1, .15):
                    assert neutral_axis(height01, gust_gain, phase, strength) == (0.0, height01, 0.0)
                points = [neutral_axis(i / 256, gust_gain, phase, strength) for i in range(257)]
                assert all(isfinite(v) for point in points for v in point)
                x, y, z = points[-1]
                assert sqrt(x * x + z * z) < .04
                assert .998 <= y <= 1.0
                arc = sum(sqrt(sum((a - b) ** 2 for a, b in zip(before, after)))
                          for before, after in zip(points, points[1:]))
                maximum_arc_error = max(maximum_arc_error, abs(arc - 1.0))
                cases += 1
    assert maximum_arc_error < .0015
    print(f"AARIS_WIND_ARC_CONTRACT_PASS cases={cases} max_relative_length_error={maximum_arc_error:.7f}")

    # CPU-precomputed inverse radius squared is algebraically equivalent to
    # the old per-vertex divide for both interaction radii.
    for radius in (1.25, 2.6):
        inv_r2 = 1.0 / (radius * radius)
        for step in range(1001):
            d = radius * step / 1000.0
            old_radial = (d * d) / (radius * radius)
            new_radial = (d * d) * inv_r2
            assert abs(old_radial - new_radial) < 1e-12

    # Ground response is finite and direction-continuous through the player
    # center, and fades to zero at both the horizontal and vertical bounds.
    def interaction(x, y, height):
        d2 = x * x
        r2 = 1.25 * 1.25
        if d2 >= r2 or abs(y) >= 1.8:
            return 0.0
        vertical = clamp01((1.8 - abs(y)) * 1.25)
        bend = (1.0 - d2 / r2) ** 2 * smooth(vertical) * clamp01(height) ** 2 * .45
        return bend * x / sqrt(d2 + .0144)

    assert interaction(0, 0, 1) == 0
    assert interaction(.3, 0, 0) == 0
    assert abs(interaction(1.24999, 0, 1)) < 1e-8
    assert abs(interaction(.3, 1.79999, 1)) < 1e-8
    assert abs(interaction(.00001, 0, 1) - interaction(-.00001, 0, 1)) < .0001
    # Both the full-contact shoulder and release boundary must be C1
    # when crossing heights on a slope or returning from a jump.
    eps = 1e-5
    for boundary in (-1.8, -1.0, 1.0, 1.8):
        for side in (-1, 1):
            assert abs(interaction(.3, boundary + side * eps, 1) -
                       interaction(.3, boundary, 1)) / eps < 0.0001
    for x in (.2, .6, 1.1):
        for y in (0, .8, 1.2, 1.5, 1.799):
            assert 0 <= interaction(x, y, 1) <= .45
            assert interaction(x, y, 0) == 0



def check_canopy_asset_bindings():
    """Every native bush family uses the active terrain-detail graph."""
    details = TREE.parent / "Details"
    expected = {
        "Bush.asset": .86, "Bush_Dry.asset": 1.08,
        "Bush_Twig.asset": .52, "Shrub.asset": .35,
        "Fern.asset": .38, "Heather.asset": .92, "Bush_Red.mat": 2.13,
    }
    for name, height in expected.items():
        path = details / "Materials" / name
        mat = path.read_text()
        assert not mat.startswith("version https://git-lfs.github.com/spec/v1"), (
            f"{name}: hydrate the native ground-foliage material LFS objects before this check")
        assert "guid: dfa3b96612ed4df4a97b7fd06217ba23" in mat, name
        assert "m_EnableInstancingVariants: 1" in mat, name
        assert "_AlphaClip: 1" in mat and "_Cull: 0" in mat, name
        profile = re.search(r"_AarisCanopyProfile: \{r: ([\d.]+), g: ([\d.]+), b: ([\d.]+), a: ([\d.]+)\}", mat)
        assert profile, name
        strength, center, gradient, tint = map(float, profile.groups())
        assert 0 < strength <= 1 and 0 < center < height and gradient > 0 and 0 < tint <= 1, name
        assert float(re.search(r"_GroundFalloff: ([\d.]+)", mat).group(1)) == height
        assert "m_CustomRenderQueue: 2450" in mat, name
    red = (details / "Materials/Bush_Red.mat").read_text()
    for guid in ("1933fb8bd6eed9d429dd93c5de2f061c", "90a6b9df8334d6040b2ae1928aaab244",
                 "cfc599ff14b5f5d45bcdacfde81269a4", "d2418be9721fd3e40b01f6a5f3c43325"):
        assert guid in red
    red_meta = TREE.parent / "Foliage/Red_Bush/Textures/Red_Bush_BaseColor.tif.meta"
    assert "mipMapsPreserveCoverage: 1" in red_meta.read_text()
    assert "alphaTestReferenceValue: 0.5" in red_meta.read_text()
    for name in ("Cypress_Forest_Desktop.mat", "Cypress_Forest_Desktop_Distant.mat"):
        assert "m_CustomRenderQueue: -1" in (TREE / "Cypress/Materials" / name).read_text()
    graph = (FOLIAGE / "TerrainGrass.shadergraph").read_text().strip()
    bs = [json.loads(x) for x in re.split(r"\n\s*\n(?=\{)", graph)]
    by = {o["m_ObjectId"]: o for o in bs}
    assert len(by) == len(bs)
    root = bs[0]
    profile = next(o for o in bs if o.get("m_OverrideReferenceName") == "_AarisCanopyProfile")
    assert profile["m_Value"] == {"x": 0., "y": .4, "z": 1., "w": 1.}
    assert profile["m_ObjectId"] in {o["m_Id"] for o in root["m_Properties"]}
    frame = next(o for o in bs if o.get("m_FunctionName") == "AarisDetailCanopyFrame")
    assert frame["m_FunctionSource"] == "83cdd9a72e5c4ae1bb9278de809f7261"
    assert frame["m_Precision"] == 1
    outputs = {}
    inbound = set()
    for edge in root["m_Edges"]:
        src, dst = edge["m_OutputSlot"], edge["m_InputSlot"]
        for t in (src, dst):
            node = by[t["m_Node"]["m_Id"]]
            assert any(by[r["m_Id"]]["m_Id"] == t["m_SlotId"] for r in node["m_Slots"])
        k = (dst["m_Node"]["m_Id"], dst["m_SlotId"])
        assert k not in inbound, k
        inbound.add(k)
        if src["m_Node"]["m_Id"] == frame["m_ObjectId"]:
            outputs[src["m_SlotId"]] = by[dst["m_Node"]["m_Id"]]["m_Name"]
    assert outputs == {5: "VertexDescription.Normal", 6: "VertexDescription.Tangent"}
    depth = (FOLIAGE / "AarisSpeedTree8Mobile.shader").read_text().split('Name "DepthNormals"')[1]
    assert "#pragma shader_feature_local EFFECT_SUBSURFACE" in depth
    assert "#pragma shader_feature_local EFFECT_BILLBOARD" in depth
    passes = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    assert passes.count("AarisTreeCanopyFrame(input);") == 2
    assert "float4 probeOcclusion       : TEXCOORD9;" in passes
    assert "input.interpolated.probeOcclusion," in passes
    assert "inputData.shadowMask = half4(1, 1, 1, 1);" in passes
    assert "if (geometry <= GEOM_TYPE_FROND)" in passes
    assert passes.count("AlphaDiscard(alpha, 0.3333)") == 3


def check_canopy_math():
    """Stress outward hemisphere, degenerate tangent frames and root pinning."""
    from math import sqrt, isfinite
    from random import Random
    hlsl = (FOLIAGE / "CustomFunctions/AarisFoliageCanopy.hlsl").read_text()
    for term in ("AarisVolumeNormalOS", "AarisCanopyTangentOS", "Profile.x > 0.001",
                 "2.0 * min(dot(n, crown), 0.0)", "dot(projected, projected)",
                 "MotionFade - 0.64", "fade >= 0.999"):
        assert term in hlsl
    # Finishing the wind animation must not turn all leaf normals skyward.
    assert "float fade = saturate(DistanceFade);" in hlsl
    assert "lerp(Profile.x, 1.0, far)" in hlsl
    assert "volume = AarisUnitOr(gradient," in hlsl
    assert not any(s in hlsl for s in ("SAMPLE_TEXTURE", "tex2D", "sin(", "cos(", "pow(", "Raycast", "ComputeBuffer"))
    def dot(a, b): return sum(x*y for x,y in zip(a,b))
    def add(a,b): return tuple(x+y for x,y in zip(a,b))
    def mul(a,b): return tuple(x*b for x in a)
    def unit(a, fallback=(0.,1.,0.)):
        d = dot(a,a)
        return mul(a,1/sqrt(d)) if d > 1e-8 else fallback
    def cross(a,b):
        return (a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0])
    def volume(n, gradient, strength):
        n, c = unit(n), unit(gradient)
        n = add(n,mul(c,-2*min(dot(n,c),0)))
        return unit(add(mul(n,1-strength),mul(c,strength)),c)
    rng = Random(61125)
    for _ in range(12000):
        n = tuple(rng.uniform(-1,1) for _ in range(3))
        radial = tuple(rng.uniform(-2,2) for _ in range(3))
        if _ % 1000 == 0: n, radial = (0,0,0),(0,0,0)
        if _ % 251 == 0: n = mul(unit(radial),-1)
        c = unit(radial)
        out = volume(n,radial,rng.uniform(.32,.78))
        assert all(isfinite(x) for x in out) and abs(dot(out,out)-1) < 1e-6
        assert dot(out,c) >= -1e-6
        tangent = out if _ % 71 == 0 else n
        projected = add(tangent,mul(out,-dot(tangent,out)))
        fallback = unit(cross((0,1,0) if abs(out[1])<.9 else (1,0,0),out))
        tangent = unit(projected,fallback)
        assert abs(dot(tangent,out)) < 1e-6
        assert abs(dot(tangent,tangent)-1) < 1e-6
        # The contact deformation is a shear along the rest-height axis.
        # Transform tangents by its Jacobian and normals by inverse transpose.
        slope = tuple(rng.uniform(-.65, .65) for _ in range(3))
        bent_tangent = add(tangent, mul(slope, tangent[1]))
        bent_normal = unit(add(out, (0, -dot(out, slope) / (1 + slope[1]), 0)))
        assert all(isfinite(x) for x in bent_normal)
        assert abs(dot(bent_normal, bent_tangent)) < 1e-6
    # Fastest/distant SpeedTree leaves use a normalized hemispherical frame.
    # For any unit authored normal, the 0.62 upward blend cannot invert the
    # canopy and stays finite; no gradient/crown reconstruction is needed.
    for _ in range(4000):
        n = unit(tuple(rng.uniform(-1, 1) for _ in range(3)))
        fast = unit((n[0] * .38, n[1] * .38 + .62, n[2] * .38))
        assert all(isfinite(x) for x in fast)
        assert abs(dot(fast, fast) - 1) < 1e-6
        assert fast[1] > 0

    # The shared distance curve has zero slope at both ends. Far foliage
    # uses the cheap upward normal/tangent and retains its full silhouette.
    def canopy_fade(x):
        v = max(0, min(1, (x-.64)*2.7777778))
        return v*v*(3-2*v)
    curve = [canopy_fade(i/1000) for i in range(1001)]
    assert all(a <= b for a,b in zip(curve,curve[1:]))
    assert canopy_fade(.64) == 0 and abs(canopy_fade(1)-1) < 1e-8
    assert canopy_fade(.64001) < 1e-7 and 1-canopy_fade(.99999) < 1e-7
    # A root stays fixed for every authored shrub height; tiny shrubs cannot
    # move as far as the large red bush. Horizontal contact is bounded.
    for h in (.35,.52,.86,1.08,2.13):
        for y in (0,h*.2,h*.5,h):
            height = max(0,min(1,y/max(h,.05)))
            for d in (0,.1,.7,1.24999,1.25):
                f = max(0,1-d*d/(1.25*1.25))
                bend=f*f*height*height*.45*min(1,max(h,.25))
                assert 0 <= bend <= .45
                if y == 0 or d >= 1.25: assert bend == 0
    # Approximate lobe has a finite energy limit, lower than the old 0.92
    # unsaturated root glow; no new shadow/texture reads are needed.
    for radius in (0,.125,.5,1):
        for i in range(-100,101):
            ndl=i*.01
            back=max(0,min(1,(radius-ndl)/(1+radius)))
            wrapped=back*back*(3-2*back)
            rim=(1-abs(ndl))**2
            transmit=(.14+.23*radius)*wrapped+.10*rim*(.35+.65*back)
            assert 0 <= transmit <= .47 + 1e-9


def check_vertical_canopy_exposure_math():
    tree = (FOLIAGE / "CustomFunctions/AarisSpeedTree8MobilePasses.hlsl").read_text()
    ground = (FOLIAGE / "CustomFunctions/PseudoSubsurface.hlsl").read_text()
    for term in (
        "float crownExposure = 0.5;",
        "crownExposure = saturate(leafAnchorOS.y * _ST_WindGlobal.z);",
        "(crownExposure - 0.5) * 0.44",
        "* stayNear;",
    ):
        assert term in tree
    assert "half canopyExposure = (Height01 - 0.5h) * profileStrength;" in ground
    assert "canopyExposure * half3(0.040h, 0.028h, -0.018h)" in ground

    for leaf in (0.0, .2, .5, .8, 1.0):
        for exposure in (0.0, .25, .5, .75, 1.0):
            for tree_tone in (0.0, .25, .5, .75, 1.0):
                for macro in (0.0, .25, .5, .75, 1.0):
                    common = tree_tone * .62 + macro * .38
                    offset = ((leaf - .5) * .48 + (exposure - .5) * .44)
                    for stay_near in (0.0, .25, .5, .75, 1.0):
                        tint = max(0.0, min(1.0, common + offset * stay_near))
                        assert abs(tint - common) <= .46 * stay_near + 1e-9
    coeff=(.040,.028,-.018)
    for profile in (0.0,.25,.5,.75,1.0):
        for height in (0.0,.25,.5,.75,1.0):
            exposure=(height-.5)*profile
            delta=tuple(exposure*c for c in coeff)
            assert -.0200001 <= delta[0] <= .0200001
            assert -.0140001 <= delta[1] <= .0140001
            assert -.0090001 <= delta[2] <= .0090001
            if profile == 0.0:
                assert delta == (0.0,0.0,-0.0)


def check_tactical_bush_scatter():
    world = ROOT / "Assets/AarisWorld"
    terrain = FOLIAGE.parent
    model = terrain / "Prefabs/Details/Models/TacticalBush.asset"
    material = world / "Generated/TacticalBush.mat"
    placements = world / "Generated/TacticalBushPlacements.bytes"
    script = world / "Scripts/AarisTacticalBushScatter.cs"
    scene = (terrain / "Scenes/TerrainDemoScene.unity").read_text()
    # Unity is free to serialize a component before its owning GameObject.
    objects = re.findall(r"(?ms)^--- !u!(\d+) &(-?\d+)\n(.*?)(?=^--- !u!|\Z)", scene)
    terrain_roots = [(oid, body) for kind, oid, body in objects
               if kind == "1" and re.search(r"(?m)^  m_Name: Terrain_2x2\s*$", body)]
    assert len(terrain_roots) == 1
    terrain_id, terrain_body = terrain_roots[0]
    script_guid = re.search(r"(?m)^guid: ([a-f0-9]{32})$", Path(str(script) + ".meta").read_text())[1]
    components = [(oid, body) for kind, oid, body in objects if kind == "114"
                  and f"guid: {script_guid}" in body
                  and f"m_GameObject: {{fileID: {terrain_id}}}" in body]
    assert len(components) == 1
    component_id, component = components[0]
    assert f"component: {{fileID: {component_id}}}" in terrain_body
    assert "m_EditorClassIdentifier: Assembly-CSharp::Aaris.MapReview.AarisTacticalBushScatter" in component
    for asset in (model, material, placements):
        guid = re.search(r"(?m)^guid: ([a-f0-9]{32})$", Path(str(asset) + ".meta").read_text())[1]
        assert f"guid: {guid}" in component

    mesh = model.read_text()
    assert "indexCount: 819" in mesh and "m_VertexCount: 284" in mesh
    vertices = list(struct.iter_unpack("<14f", bytes.fromhex(
        re.search(r"(?m)^    _typelessdata: ([0-9a-f]+)$", mesh)[1])))
    assert len(vertices) == 284 and all(math.isfinite(value) for vertex in vertices for value in vertex)
    assert abs(max(v[1] for v in vertices) - .80768806) < 1e-6
    assert min(v[1] for v in vertices) < 0
    indices = bytes.fromhex(re.search(r"(?m)^  m_IndexBuffer: ([0-9a-f]+)$", mesh)[1])
    assert len(indices) == 819 * 2 and max(index for index, in struct.iter_unpack("<H", indices)) < 284

    magic, count = struct.unpack_from("<4sI", placements.read_bytes())
    assert magic == b"AB01" and count == 328
    positions = list(struct.iter_unpack("<6f", placements.read_bytes()[8:]))
    assert len(positions) == count and len({(x, z) for x, _, z, *_ in positions}) == count
    assert all(math.isfinite(value) for position in positions for value in position)
    assert all(-1000 < x < 1000 and -1000 < z < 1000 and y > -36
               and 2.50 <= width <= 2.77 and 1.52 <= height <= 1.65 and 0 <= yaw < 360
               for x, y, z, width, height, yaw in positions)
    quadrants = {(int((x + 1000) / 500), int((z + 1000) / 500)) for x, _, z, *_ in positions}
    assert len(quadrants) == 16

    mat = material.read_text()
    atlas = (terrain / "Prefabs/Details/Textures/Bush_A_BaseColor.tif.meta").read_text()
    assert "m_EnableInstancingVariants: 1" in mat and "_ALPHATEST_ON" in mat and "_ZWrite: 1" in mat
    assert "mipMapsPreserveCoverage: 1" in atlas
    cutoff = re.search(r"alphaTestReferenceValue: (\S+)", atlas)[1]
    assert f"Vector1_a5b8b09028ce49a39f4d090894c89e22: {cutoff}" in mat
    assert "Distance_Fade_End: 32768" in mat
    submit = script.read_text()
    assert "CoverDistance = 600f" in submit and "BatchSize = 96" in submit
    assert "RenderMeshInstanced" in submit and "worldBounds = batchBounds" in submit
    assert "shadowCastingMode = ShadowCastingMode.Off" in submit


if __name__ == "__main__":
    check_graph()
    check_interaction()
    check_distant_grass()
    check_scope_cache()
    check_red_bush_broadphase()
    check_mobile_transmission()
    check_ground_transmission_edge_gate_math()
    check_ground_site_macro_tone_math()
    check_neutral_ground_chroma_fastpath()
    check_ground_detail_mips()
    check_grass_lighting()
    check_falling_leaf_coverage()
    check_speedtree_materials()
    check_filtered_canopy()
    check_tree_graph_illusions()
    check_custom_speedtree_shader()
    check_tree_indirect_light_and_facing()
    check_billboard_card_overdraw()
    check_speedtree_view_edge_lobe_math()
    check_fastest_leaf_lighting_budget()
    check_forest_macro_tone_math()
    check_hue_variation_finite()
    check_mobile_leaf_wind()
    check_continuous_wind_math()
    check_canopy_asset_bindings()
    check_canopy_math()
    check_vertical_canopy_exposure_math()
    check_tactical_bush_scatter()
    print("AARIS_MOBILE_FOLIAGE_CONTRACT_PASS")
    print("28 foliage source/math groups checked")
