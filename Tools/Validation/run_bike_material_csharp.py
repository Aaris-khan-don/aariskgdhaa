#!/usr/bin/env python3
"""Compile/test the production bike material coroutine with Mono stubs.

This isolates the actual C# method text without modifying Unity Assets or
claiming that a full Unity Editor assembly has compiled.
"""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
SOURCE = (ROOT / "Assets/AarisWorld/Scripts/AarisRoadsideBikeScenery.cs").read_text(encoding="utf-8")


def method(signature):
    start = SOURCE.index(signature)
    brace = SOURCE.index("{", start)
    depth = 0
    for end in range(brace, len(SOURCE)):
        if SOURCE[end] == "{":
            depth += 1
        elif SOURCE[end] == "}":
            depth -= 1
            if depth == 0:
                return SOURCE[start:end + 1]
    raise AssertionError("Unterminated production method: " + signature)


WRAPPER = method("private void SetupMaterials()")
BUILDER = method("private System.Collections.IEnumerator BuildMaterialsAcrossFrames(bool stagger)")
PAINT = method("private static void SetBikePaintColour(Material material, Color tone)")
HARNESS = """using System;
using System.Collections.Generic;
namespace Aaris.MapReview
{
    internal sealed class Shader
    {
        internal static bool subjectSupported = true;
        internal static bool automotiveSupported = true;
        internal bool isSupported;
        internal string name;
        public static Shader Find(string name)
        {
            bool supported = name == "Aaris/Mobile Subject Lit" ? subjectSupported :
                name == "Aaris/Mobile Automotive Lit" ? automotiveSupported : true;
            return new Shader { name = name, isSupported = supported };
        }
    }

    internal static class AarisShaderCache
    {
        internal static Shader Find(string name) { return Shader.Find(name); }
    }

    internal struct Color
    {
        public float r, g, b;
        public Color(float red, float green, float blue)
        { r = red; g = green; b = blue; }
        public static Color white { get { return new Color(1f,1f,1f); } }
        public static Color operator *(Color c, float scale)
        { return new Color(c.r * scale, c.g * scale, c.b * scale); }
    }

    internal sealed class Texture2D { }

    internal sealed class ResourceRequest
    {
        public object asset;
        public bool isDone { get; set; }
    }

    internal static class Resources
    {
        internal static int syncLoads;
        public static T Load<T>(string path) where T : new()
        {
            if (path != "AarisVehicles/Authored/AarisRoadBikeTyreNormal")
                throw new Exception("Unexpected synchronous Resources path");
            syncLoads++;
            return new T();
        }
    }

    internal sealed class Material
    {
        internal static int created;
        public string name;
        public bool enableInstancing;
        public Shader shader;
        internal readonly Dictionary<string,Color> colors = new Dictionary<string,Color>();
        internal readonly HashSet<string> keywords = new HashSet<string>();
        internal readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        public void SetTexture(string key, Texture2D value) { textures[key] = value; }
        public Material(Shader shader) { this.shader = shader; created++; }
        public Material(Material original)
        {
            shader = original.shader; created++;
            foreach (var item in original.colors) colors[item.Key] = item.Value;
            keywords.UnionWith(original.keywords);
        }
        public void SetColor(string key, Color value) { colors[key] = value; }
        public void SetFloat(string key, float value) { }
        public bool HasProperty(string key)
        { return !key.StartsWith("_Aaris") || shader.name == "Aaris/Mobile Automotive Lit"; }
        public void EnableKeyword(string name) { keywords.Add(name); }
        public void DisableKeyword(string name) { keywords.Remove(name); }
    }

    internal static class AarisMobileStreamingFrameGate
    {
        internal static int claims;
        internal static int loadAttempts;
        internal static ResourceRequest pending;
        public static ResourceRequest TryStartOptionalLoadAsync<T>(string path) where T : new()
        {
            if (path != "AarisVehicles/Authored/AarisRoadBikeTyreNormal")
                throw new Exception("Unexpected asynchronous Resources path");
            if (loadAttempts++ == 0) return null;
            pending = new ResourceRequest { asset = new T() };
            return pending;
        }

        public static bool TryClaimOptionalModelBuild()
        { claims++; return true; }
    }

    internal sealed class BikeBuildFixture
    {
        private bool enabled = true;
        private bool isActiveAndEnabled { get { return enabled; } }
        private readonly Material[] surfaces = new Material[8];
        private readonly Material[] paintVariants = new Material[4];
        private bool bikeMaterialsReady;
        private const string TyreNormalResource = "AarisVehicles/Authored/AarisRoadBikeTyreNormal";
        private Texture2D tyreNormal;
#if UNITY_ANDROID && !UNITY_EDITOR
        private ResourceRequest tyreNormalRequest;
#endif
        private bool tyreNormalResolved;

        __WRAPPER__

        __BUILDER__

        __PAINT__

        public static void Main()
        {
            var bike = new BikeBuildFixture();
#if UNITY_ANDROID && !UNITY_EDITOR
            var work = bike.BuildMaterialsAcrossFrames(true);
            if (!work.MoveNext() || AarisMobileStreamingFrameGate.pending != null ||
                Resources.syncLoads != 0 || Material.created != 0)
                throw new Exception("Deferred tyre texture spent the material frame");
            if (!work.MoveNext() || AarisMobileStreamingFrameGate.pending == null ||
                bike.bikeMaterialsReady || Material.created != 0)
                throw new Exception("Texture was used before the async load completed");
            AarisMobileStreamingFrameGate.pending.isDone = true;
            // Native materials begin after the initial gate yield.
            int[] expected = { 0, 2, 4, 6, 8, 11 };
            for (int i = 0; i < expected.Length; i++)
            {
                bool hasMore = work.MoveNext();
                if (Material.created != expected[i])
                    throw new Exception("Material burst at slice " + i
                        + " actual=" + Material.created);
                if (hasMore != (i < 5))
                    throw new Exception("Incorrect yield boundary at slice " + i);
                if (bike.bikeMaterialsReady != (i == 5))
                    throw new Exception("Half-built palette became visible");
            }
            if (AarisMobileStreamingFrameGate.claims != 5 ||
                AarisMobileStreamingFrameGate.loadAttempts != 2 ||
                Resources.syncLoads != 0 ||
                bike.tyreNormal != AarisMobileStreamingFrameGate.pending.asset)
                throw new Exception("Android texture import or material scheduling changed");

            // Other Android GPUs must keep exact original one-shot behavior.
            var fast = new BikeBuildFixture();
            Material.created = 0;
            AarisMobileStreamingFrameGate.claims = 0;
            fast.SetupMaterials();
            if (!fast.bikeMaterialsReady || Material.created != 11 ||
                AarisMobileStreamingFrameGate.claims != 0 || Resources.syncLoads != 1)
                throw new Exception("Fast Android setup was altered");
#else
            bike.SetupMaterials();
            if (!bike.bikeMaterialsReady || Material.created != 11 ||
                AarisMobileStreamingFrameGate.claims != 0 || Resources.syncLoads != 1)
                throw new Exception("Editor/desktop original setup was altered");
#endif
            if (bike.paintVariants[0] != bike.surfaces[0])
                throw new Exception("Original paint slot alias changed");
            for (int i = 0; i < bike.surfaces.Length; i++)
            {
                string expectedShader = i == 0 ? "Aaris/Mobile Automotive Lit" :
                    (i == 2 || i == 5) ? "Aaris/Mobile Subject Lit" : "Universal Render Pipeline/Lit";
                if (bike.surfaces[i].shader.name != expectedShader)
                    throw new Exception("Incorrect subject finish for slot " + i);
                if (bike.surfaces[i].keywords.Contains("_AARIS_AUTOMOTIVE_FINISH") != (i == 0))
                    throw new Exception("Automotive finish leaked to a non-paint surface");
                if (bike.surfaces[i].keywords.Contains("_NORMALMAP") != (i == 1) ||
                    bike.surfaces[i].textures.ContainsKey("_BumpMap") != (i == 1))
                    throw new Exception("Tyre normal map leaked to another material");
                if (i == 1 && bike.surfaces[i].textures["_BumpMap"] != bike.tyreNormal)
                    throw new Exception("The tyre slot did not reuse the loaded texture");
                if (bike.surfaces[i].keywords.Contains("_EMISSION") != (i == 6))
                    throw new Exception("Parked emission must be limited to the rear lens");
                if (bike.surfaces[i].keywords.Contains("_CLEARCOAT"))
                    throw new Exception("Undeclared legacy coat keyword retained");
            }
            for (int i = 0; i < bike.paintVariants.Length; i++)
            {
                Color baseTone = bike.paintVariants[i].colors["_BaseColor"];
                if (baseTone.r != 1f || baseTone.g != 1f || baseTone.b != 1f)
                    throw new Exception("Dedicated pigment was multiplied by a second tint");
                if (!bike.paintVariants[i].keywords.Contains("_AARIS_AUTOMOTIVE_FINISH"))
                    throw new Exception("Paint clone lost its shared finish variant");
            }
            if (Math.Abs(bike.paintVariants[1].colors["_AarisPaintColor"].r - .23f) > .00001f)
                throw new Exception("Paint clone was not assigned its selected pigment");
            Shader.automotiveSupported = false;
            var paintFallback = new BikeBuildFixture();
            paintFallback.SetupMaterials();
            if (paintFallback.surfaces[0].shader.name != "Universal Render Pipeline/Lit" ||
                paintFallback.surfaces[2].shader.name != "Aaris/Mobile Subject Lit" ||
                paintFallback.surfaces[5].shader.name != "Aaris/Mobile Subject Lit")
                throw new Exception("Paint fallback incorrectly changed the alloy or headlamp shader");
            if (Math.Abs(paintFallback.paintVariants[1].colors["_BaseColor"].r - .23f) > .00001f ||
                paintFallback.paintVariants[1].colors.ContainsKey("_AarisPaintColor"))
                throw new Exception("Ordinary Lit fallback lost its visible selected color");
            Shader.subjectSupported = false;
            var fallback = new BikeBuildFixture();
            fallback.SetupMaterials();
            foreach (var surface in fallback.surfaces)
                if (surface.shader.name != "Universal Render Pipeline/Lit")
                    throw new Exception("Unsupported subject shader selected");
            Console.WriteLine("BIKE_MATERIAL_PRODUCTION_CSHARP_PASS");
        }
    }
}
""".replace("__WRAPPER__", WRAPPER).replace("__BUILDER__", BUILDER).replace("__PAINT__", PAINT)


def main():
    mcs = shutil.which("mcs")
    mono = shutil.which("mono")
    if not mcs or not mono:
        raise SystemExit("Mono mcs + mono required for isolated production C# method test")
    with tempfile.TemporaryDirectory(dir="/tmp", prefix="aaris-bike-material-csharp-") as tmp:
        root = Path(tmp)
        program = root / "BikeMaterialHarness.cs"
        program.write_text(HARNESS, encoding="utf-8")
        for suffix, flags in (
            ("desktop", []),
            ("android", ["-define:UNITY_ANDROID"]),
        ):
            exe = root / (suffix + ".exe")
            subprocess.run(
                [mcs, "-langversion:latest", "-out:" + str(exe), *flags, str(program)],
                check=True, timeout=45,
            )
            result = subprocess.run([mono, str(exe)], check=True,
                                    text=True, capture_output=True, timeout=20)
            assert "BIKE_MATERIAL_PRODUCTION_CSHARP_PASS" in result.stdout, result.stdout
            print(suffix + ": " + result.stdout.strip())


if __name__ == "__main__":
    main()
