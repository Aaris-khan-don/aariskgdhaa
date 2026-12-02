using System;
using Aaris.MapReview;
using UnityEngine;

internal static class FoliageReactionTests
{
    private static int checks;
    private static void Assert(bool value, string name)
    { checks++; if (!value) throw new Exception("Foliage reaction failed: " + name); }
    private static void Near(Vector3 actual, Vector3 expected, float tolerance, string name)
    {
        Assert((actual - expected).sqrMagnitude <= tolerance * tolerance, name);
    }

    internal static void Run()
    {
        var owner = new UnityEngine.Object();
        Time.timeAsDouble = 100d;
        Camera.main = null;
        AarisFoliageReactions.Enable(owner);
        var blastA = new Vector3(-1, 0, 0);
        var blastB = new Vector3(0, 0, -2);
        int first = AarisFoliageReactions.AddExplosion(blastA, 16);
        Time.timeAsDouble += 0.08;
        int second = AarisFoliageReactions.AddExplosion(blastB, 12);
        Assert(first > 0 && second > first, "independent event identities");
        Assert(AarisFoliageReactions.AddExplosion(new Vector3(2, 0, 0), 10) == -1,
            "third event cannot replace an active bend");
        Vector3 root = Vector3.zero;
        Vector3 point = new Vector3(0.7f, 5, 0.2f);
        Time.timeAsDouble = 100.39;
        AarisFoliageReactions.CurrentMotion(point, root, 6, out Vector3 position, out Vector3 velocity);
        Vector3 expectedPosition = point +
            AarisFoliageReactions.Displacement(point, root, 6, blastA, 16, 0.39f) +
            AarisFoliageReactions.Displacement(point, root, 6, blastB, 12, 0.31f);
        Vector3 expectedVelocity =
            AarisFoliageReactions.Velocity(point, root, 6, blastA, 16, 0.39f) +
            AarisFoliageReactions.Velocity(point, root, 6, blastB, 12, 0.31f);
        Near(position, expectedPosition, 0.000001f, "overlap samples original anchor for each event");
        Near(velocity, expectedVelocity, 0.000001f, "overlap velocity is same signed sum");
        Assert(velocity.x < 0 && velocity.z < 0, "returning branches move opposite their blast");
        const double step = 0.0002d;
        Time.timeAsDouble = 100.39 - step;
        AarisFoliageReactions.CurrentMotion(point, root, 6, out Vector3 before, out _);
        Time.timeAsDouble = 100.39 + step;
        AarisFoliageReactions.CurrentMotion(point, root, 6, out Vector3 after, out _);
        Near((after - before) / (float)(2 * step), velocity, 0.002f, "analytic release velocity matches derivative");

        foreach (float shoulder in new[] { 0f, 0.16f, 0.72f, 1.12f })
        {
            float left = AarisFoliageReactions.Response(shoulder - 0.00001f, out float leftSpeed);
            float right = AarisFoliageReactions.Response(shoulder + 0.00001f, out float rightSpeed);
            Assert(Math.Abs(left - right) < 0.00001f, "position continuous at response shoulder");
            Assert(Math.Abs(leftSpeed - rightSpeed) < 0.003f, "velocity continuous at response shoulder");
        }
        float response = AarisFoliageReactions.Response(0.9f, out _);
        Assert(response < 0, "signed recoil survives negative part of spring");
        Assert(Math.Abs(AarisFoliageReactions.TravelDelay(new Vector3(12, 0, 0), Vector3.zero) - 9f / 35f) < 0.000001f,
            "far arrival uses same near grace radius");
        Near(AarisFoliageReactions.Displacement(point, root, 6, new Vector3(12, 0, 0), 16, 0.1f),
            Vector3.zero, 0, "tree cannot bend before local arrival");
        Near(AarisFoliageReactions.Velocity(point, root, 6, blastA, 0, 0.4f),
            Vector3.zero, 0, "invalid radius finite");
        Time.timeAsDouble = 103;
        AarisFoliageReactions.Advance();
        AarisFoliageReactions.CurrentMotion(point, root, 6, out position, out velocity);
        Near(position, point, 0, "all expired events restore original anchor");
        Near(velocity, Vector3.zero, 0, "all expired velocities clear");
        Assert(Shader.integers[Shader.PropertyToID("_AarisFoliageShockCount")] == 0,
            "no active events selects cheap GPU path");
        AarisFoliageReactions.Disable(owner);
        Assert(AarisFoliageReactions.AddExplosion(blastA, 16) == -1, "disabled owner refuses globals");
        Console.WriteLine("AARIS_FOLIAGE_REACTIONS_CS_PASS assertions=" + checks);
    }
}
