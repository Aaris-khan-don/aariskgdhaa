// Run the production profile and interpolation code against controlled engine
// properties. This does not render a Unity scene or evaluate an animation clip.
using System;
using Aaris.MapReview;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UnityEngine
{
    public enum LightType { Directional, Point }
    public enum LightmapBakeType { Baked, Mixed, Realtime }
    public enum LightShadows { None, Hard, Soft }
    public enum FindObjectsSortMode { None, InstanceID }
    public struct LightBakingOutput { public bool isBaked; public LightmapBakeType lightmapBakeType; }
    public static class RenderSettings { public static Light sun; }
    public class Object
    {
        internal bool destroyed;
        internal int id;
        internal static Light[] lights;
        public static T[] FindObjectsByType<T>(FindObjectsSortMode sort) where T : Object
        {
            var result = (T[])lights.Clone();
            if (sort == FindObjectsSortMode.InstanceID)
                Array.Sort(result, (a, b) => a.id.CompareTo(b.id));
            return result;
        }
        private static bool Missing(Object o) => ReferenceEquals(o, null) || o.destroyed;
        public static bool operator ==(Object a, Object b) =>
            ReferenceEquals(a, b) || (Missing(a) && Missing(b));
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object o) => ReferenceEquals(this, o);
        public override int GetHashCode() => base.GetHashCode();
    }
    public sealed class Light : Object
    {
        public LightShadows shadows = LightShadows.Soft;
        public LightType type = LightType.Directional;
        public bool isActiveAndEnabled = true;
        public float intensity = 1f;
        public LightBakingOutput bakingOutput;
    }
    public static class Mathf
    {
        public static int Min(int a, int b) => Math.Min(a, b);
        public static float Min(float a, float b) => Math.Min(a, b);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static bool Approximately(float a, float b) => Math.Abs(a - b) < .000001f;
        public static float Clamp01(float f) => Max(0, Min(1, f));
        public static float InverseLerp(float a, float b, float v) => Clamp01((v - a) / (b - a));
        public static float Pow(float a, float b) => (float)Math.Pow(a, b);
    }
}

namespace UnityEngine.Rendering.Universal
{
    public sealed class UniversalRenderPipelineAsset : UnityEngine.Object
    {
        public float renderScale = 1f, shadowDistance = 120f;
        public int msaaSampleCount = 4, shadowCascadeCount = 2, mainLightShadowmapResolution = 4096;
        public bool supportsHDR = true;
    }
}

static class MobileVisualPolicyTests
{
    static int checks, failures;
    static void Check(bool pass, string label)
    {
        checks++;
        if (pass) return;
        failures++;
        Console.Error.WriteLine("FAILED " + label);
    }

    static void Profile()
    {
        var empty = default(AarisAdreno610RenderSettings);
        empty.Restore();
        Check(!empty.Applied, "default profile");
        var pipeline = new UniversalRenderPipelineAsset();
        var sun = RenderSettings.sun = new Light();
        var settings = new AarisAdreno610RenderSettings(pipeline);
        var copy = settings;
        Check(settings.Applied && sun.shadows == LightShadows.Hard && pipeline.renderScale == .8f,
            "authored sun and mobile caps");
        // A later adjustment smaller than a general float comparison tolerance
        // still belongs to the controller that wrote it.
        pipeline.renderScale = .8000004f;
        settings.Restore();
        Check(!copy.Applied && pipeline.renderScale == .8000004f && pipeline.msaaSampleCount == 4 &&
            sun.shadows == LightShadows.Soft, "restore once and preserve newer scale");
        sun.shadows = LightShadows.Hard;
        pipeline.msaaSampleCount = 1;
        copy.Restore();
        Check(pipeline.msaaSampleCount == 1 && sun.shadows == LightShadows.Hard, "stale profile copy");
        sun.shadows = LightShadows.Soft;
        settings = new AarisAdreno610RenderSettings(pipeline);
        pipeline.destroyed = true;
        Check(settings.Applied, "live light still needs restoration");
        settings.Restore();
        Check(!settings.Applied && sun.shadows == LightShadows.Soft, "orphan light restored");

        var baked = RenderSettings.sun = new Light { id = 1, intensity = 4,
            bakingOutput = new LightBakingOutput { isBaked = true, lightmapBakeType = LightmapBakeType.Baked } };
        var mixed = new Light { id = 2,
            bakingOutput = new LightBakingOutput { isBaked = true, lightmapBakeType = LightmapBakeType.Mixed } };
        var other = new Light { id = 3 };
        UnityEngine.Object.lights = new[] { baked, other, mixed };
        pipeline = new UniversalRenderPipelineAsset();
        settings = new AarisAdreno610RenderSettings(pipeline);
        Check(baked.shadows == LightShadows.Soft && mixed.shadows == LightShadows.Hard &&
            other.shadows == LightShadows.Soft, "skip fully baked sun and use stable live-light order");
        settings.Restore();
        RenderSettings.sun = null;
        UnityEngine.Object.lights = new[] { other, mixed };
        settings = new AarisAdreno610RenderSettings(pipeline);
        Check(mixed.shadows == LightShadows.Hard, "equal intensity fallback");
        settings.Restore();
        other.intensity = 2;
        settings = new AarisAdreno610RenderSettings(pipeline);
        Check(other.shadows == LightShadows.Hard && mixed.shadows == LightShadows.Soft,
            "brightness takes priority over ID");
        other.shadows = LightShadows.None;
        settings.Restore();
        Check(other.shadows == LightShadows.None, "preserve a later shadow override");
    }

    static void Blend()
    {
        Check(AarisAlsCrouchBlend.InterpTo(-float.MaxValue, float.MaxValue, 1f / 60f, 30f) == 0f,
            "opposite finite endpoints");
        Check(AarisAlsCrouchBlend.InterpTo(1e20f, .5f, 1f, 60f) == .5f, "full step reaches exact target");
        float tiny = AarisAlsCrouchBlend.InterpTo(0f, 1f, 1e8f, 1e-8f);
        Check(Math.Abs(tiny - (1d - Math.Exp(-1))) < 1e-6, "tiny speed still advances");
        Check(AarisAlsCrouchBlend.InterpTo(0f, 1f, 1f, 1e-20f) > 0f, "small representable step");
        foreach (int hz in new[] { 15, 30, 45, 60, 90, 120 })
        {
            float current = 0f;
            for (int i = 0; i < hz; i++)
            {
                float actual = AarisAlsCrouchBlend.MovingWeight(current, .72f, 1f / hz);
                Check(float.IsFinite(actual) && actual >= current && actual <= 1f, "bounded crouch blend");
                double authored = 1d - Math.Pow(5d / 6d, (i + 1) * 60d / hz);
                Check(Math.Abs(actual - authored) < .00011d, "retain authored movement response");
                current = actual;
            }
            Check(current > .9999f, "crouch movement converges");
        }
    }

    public static int Main()
    {
        Profile();
        Blend();
        Console.WriteLine("Mobile visual policy checks=" + checks + " failures=" + failures);
        return failures == 0 ? 0 : 1;
    }
}
