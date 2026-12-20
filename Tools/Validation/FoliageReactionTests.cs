using System;
using Aaris.MapReview;
using UnityEngine;

internal static class FoliageReactionTests
{
    private static readonly int CountId = Shader.PropertyToID("_AarisFoliageShockCount");
    private static readonly int OriginsId = Shader.PropertyToID("_AarisFoliageShockOrigins");
    private static readonly int AgesId = Shader.PropertyToID("_AarisFoliageShockAges");
    private static int checks;

    private static void Assert(bool value, string name)
    {
        checks++;
        if (!value) throw new Exception("Foliage reaction failed: " + name);
    }

    private static void Near(Vector3 actual, Vector3 expected, float tolerance, string name) =>
        Assert((actual - expected).sqrMagnitude <= tolerance * tolerance, name);

    private static void AdvanceTo(double time)
    {
        while (time - AarisFoliageReactions.Now > 0.00000001d)
            AarisFoliageReactions.Advance((float)Math.Min(time - AarisFoliageReactions.Now, 0.07d));
    }

    internal static void Run()
    {
        TestResponse();
        TestDispatchAndOverlap();
        Console.WriteLine("AARIS_FOLIAGE_REACTIONS_CS_PASS assertions=" + checks);
    }

    private static void TestResponse()
    {
        Vector3 root = Vector3.zero;
        var blast = new Vector3(-1f, 0f, 0f);
        var point = new Vector3(0.7f, 5f, 0.2f);
        foreach (float shoulder in new[] {0f, 0.16f, 0.72f, 1.12f})
        {
            float left = AarisFoliageReactions.Response(shoulder - 0.00001f, out float leftSpeed);
            float right = AarisFoliageReactions.Response(shoulder + 0.00001f, out float rightSpeed);
            Assert(Math.Abs(left - right) < 0.00001f, "position continuous at response shoulder");
            Assert(Math.Abs(leftSpeed - rightSpeed) < 0.003f, "velocity continuous at response shoulder");
        }
        float response = AarisFoliageReactions.Response(0.9f, out _);
        Assert(response < 0f, "signed recoil survives negative part of spring");

        var farBlast = new Vector3(-12f, 0f, 0f);
        float nearArrival = AarisFoliageReactions.TravelDelay(root, blast);
        float farArrival = AarisFoliageReactions.TravelDelay(root, farBlast);
        Assert(nearArrival == 0f && Math.Abs(farArrival - 9f / 35f) < 0.000001f,
            "far arrival uses same near grace radius");
        Near(AarisFoliageReactions.Displacement(point, root, 6f, farBlast, 16f, 0.1f),
            Vector3.zero, 0f, "tree cannot bend before local arrival");
        Vector3 near = AarisFoliageReactions.Displacement(point, root, 6f, blast, 16f, nearArrival + 0.16f);
        Vector3 far = AarisFoliageReactions.Displacement(point, root, 6f, farBlast, 16f, farArrival + 0.16f);
        Assert(near.x > far.x && far.x > 0f, "near canopies bend sooner and farther away from blast");
        Near(AarisFoliageReactions.Velocity(point, root, 6f, blast, 0f, 0.4f),
            Vector3.zero, 0f, "invalid radius finite");
        Near(AarisFoliageReactions.Velocity(point, root, 6f, blast, 16f, float.NaN),
            Vector3.zero, 0f, "invalid event age finite");

        foreach (float height in new[] {6f, 26.96f, 57.94f})
        {
            foreach (float part in new[] {0f, 0.10f, 0.15f})
            {
                var lower = new Vector3(0.25f, height * part, 0.25f);
                Near(AarisFoliageReactions.Displacement(lower, root, height, blast, 16f, 0.16f),
                    Vector3.zero, 0.000001f, "shock moved roots or the bottom 15 percent");
                Near(AarisFoliageReactions.Velocity(lower, root, height, blast, 16f, 0.08f),
                    Vector3.zero, 0.000001f, "shock gave stationary trunk a velocity");
            }
            var crown = new Vector3(0.7f, height * 0.8f, 0.2f);
            Vector3 bend = AarisFoliageReactions.Displacement(crown, root, height, blast, 16f, 0.16f);
            Assert(bend.x > 0.01f, "crown does not respond above the root lock");
            Assert(Math.Abs((crown + bend).magnitude - crown.magnitude) < 0.0001f,
                "isolated shock did not preserve distance from its pivot");
        }
    }

    private static void TestDispatchAndOverlap()
    {
        var owner = new UnityEngine.Object();
        Camera.main = null;
        AarisFoliageReactions.Enable(owner);
        AarisAudioDirector.ExplosionCount = AarisFallingLeaves.ExplosionCount = 0;
        var blasts = new[] {new Vector3(-1f, 0f, 0f), new Vector3(0f, 0f, -2f), new Vector3(2.5f, 0f, 2f)};
        float[] radii = {12f, 16f, 10f};
        double[] starts = {0d, 0.08d, 0.12d};

        for (int i = 0; i < blasts.Length; i++)
        {
            AdvanceTo(starts[i]);
            starts[i] = AarisFoliageReactions.Now;
            AarisFoliageReactions.NotifyExplosion(blasts[i], radii[i]);
            Assert(AarisAudioDirector.ExplosionCount == i + 1 && AarisFallingLeaves.ExplosionCount == i + 1,
                "one detonation did not dispatch exactly one boom and a leaf event");
            Near(AarisAudioDirector.ExplosionPosition, blasts[i], 0f, "boom changed detonation position");
            Near(AarisFallingLeaves.ExplosionPosition, blasts[i], 0f, "leaf burst changed detonation position");
            Assert(AarisFallingLeaves.ExplosionRadius == radii[i], "leaf burst changed detonation range");
            Assert(Shader.integers[CountId] == i + 1, "tree shader did not receive admitted detonation");
        }
        AarisFoliageReactions.NotifyExplosion(new Vector3(2f, 0f, 0f), 10f);
        Assert(AarisAudioDirector.ExplosionCount == 4 && AarisFallingLeaves.ExplosionCount == 3 &&
            Shader.integers[CountId] == 3, "fourth visual overran active events or lost combat audio");
        Assert(AarisFoliageReactions.AddExplosion(new Vector3(2f, 0f, 0f), 10f) == -1,
            "saturated cosmetic pool replaced an active bend");

        Vector3 root = Vector3.zero;
        var point = new Vector3(0.7f, 5f, 0.2f);
        const double derivativeStep = 0.0002d;
        AdvanceTo(0.39d - derivativeStep);
        AarisFoliageReactions.CurrentMotion(point, root, 6f, out Vector3 before, out _);
        AdvanceTo(0.39d);
        AarisFoliageReactions.CurrentMotion(point, root, 6f, out Vector3 position, out Vector3 velocity);
        Vector3 expectedPosition = point;
        Vector3 expectedVelocity = Vector3.zero;
        Vector4[] origins = Shader.globals[OriginsId];
        Vector4[] ages = Shader.globals[AgesId];
        for (int i = 0; i < blasts.Length; i++)
        {
            float age = (float)(AarisFoliageReactions.Now - starts[i]);
            expectedPosition += AarisFoliageReactions.Displacement(point, root, 6f, blasts[i], radii[i], age);
            expectedVelocity += AarisFoliageReactions.Velocity(point, root, 6f, blasts[i], radii[i], age);
            Near(new Vector3(origins[i].x, origins[i].y, origins[i].z), blasts[i], 0f,
                "overlap changed published detonation position");
            Assert(ages[i].x == age && ages[i].y == 1f && origins[i].w == radii[i],
                "shader ages or radii disagree with foliage clock");
        }
        Near(position, expectedPosition, 0.000001f, "overlap samples original anchor for each event");
        Near(velocity, expectedVelocity, 0.000001f, "overlap velocity is same signed sum");
        Assert(velocity.x < 0f && velocity.z < 0f, "returning branches move opposite their blast");
        AdvanceTo(0.39d + derivativeStep);
        AarisFoliageReactions.CurrentMotion(point, root, 6f, out Vector3 after, out _);
        Near((after - before) / (float)(2d * derivativeStep), velocity, 0.002f,
            "analytic release velocity matches derivative");

        double paused = AarisFoliageReactions.Now;
        AarisFoliageReactions.Advance(0f);
        AarisFoliageReactions.Advance(float.NaN);
        AarisFoliageReactions.Advance(float.PositiveInfinity);
        Assert(AarisFoliageReactions.Now == paused, "invalid or paused delta aged an event");
        AarisFoliageReactions.Advance(1f);
        Assert(AarisFoliageReactions.Now - paused <= 0.083334d, "lag spike skipped reaction stages");

        AdvanceTo(1.49d);
        Assert(Shader.integers[CountId] == 2, "expired slot remained in visible count");
        origins = Shader.globals[OriginsId];
        Near(new Vector3(origins[0].x, origins[0].y, origins[0].z), blasts[1], 0f,
            "expired slot did not compact GPU events");
        AdvanceTo(3d);
        AarisFoliageReactions.CurrentMotion(point, root, 6f, out position, out velocity);
        Near(position, point, 0f, "all expired events restore original anchor");
        Near(velocity, Vector3.zero, 0f, "all expired velocities clear");
        Assert(Shader.integers[CountId] == 0, "no active events selects cheap GPU path");
        AarisFoliageReactions.Disable(owner);
        Assert(AarisFoliageReactions.AddExplosion(blasts[0], radii[0]) == -1, "disabled owner refuses globals");
        var nextOwner = new UnityEngine.Object();
        AarisFoliageReactions.Enable(nextOwner);
        Assert(AarisFoliageReactions.Now == 0d && Shader.integers[CountId] == 0,
            "new match retained an active bend");
        int grenadeCount = AarisAudioDirector.ExplosionCount;
        int leafCount = AarisFallingLeaves.ExplosionCount;
        AarisFoliageReactions.NotifyVehicleExplosion(blasts[1], radii[1]);
        Assert(AarisAudioDirector.VehicleCount == 1 && AarisAudioDirector.ExplosionCount == grenadeCount,
            "vehicle blast must play only the vehicle cue");
        Near(AarisAudioDirector.VehiclePosition, blasts[1], 0f, "vehicle cue moved from the wreck");
        Assert(AarisFallingLeaves.ExplosionCount == leafCount + 1 &&
            AarisFallingLeaves.ExplosionRadius == radii[1] && Shader.integers[CountId] == 1,
            "vehicle blast must dispatch a single matching foliage reaction");
        Near(AarisFallingLeaves.ExplosionPosition, blasts[1], 0f, "vehicle leaf burst moved from the wreck");
        AarisFoliageReactions.Disable(nextOwner);
    }
}
