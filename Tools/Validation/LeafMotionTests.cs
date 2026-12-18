using System;
using System.Globalization;
using Aaris.MapReview;
using UnityEngine;

internal static class LeafMotionTests
{
    private static int checks;
    private static void Assert(bool condition, string name)
    {
        checks++;
        if (!condition) throw new Exception("Leaf motion failed: " + name);
    }

    private static void Near(float a, float b, float epsilon, string name) =>
        Assert(Math.Abs(a - b) <= epsilon, name + " actual=" + a + " expected=" + b);

    private static void Near(Vector3 a, Vector3 b, float epsilon, string name)
    {
        Near(a.x, b.x, epsilon, name + ".x");
        Near(a.y, b.y, epsilon, name + ".y");
        Near(a.z, b.z, epsilon, name + ".z");
    }

    private static AarisLeafMotion.Flight Sample(uint seed = 12459023)
    {
        var flight = AarisLeafMotion.Create(new Vector3(1, 5, 2), new Vector3(7, 1, -3),
            new Vector3(1.2f, -1, 0.6f), Vector3.up, new Vector4(0.25f, 0.25f, 0.2f, 0.2f), seed);
        flight.terminalVelocity.y = -1;
        return flight;
    }

    private static void TestReleaseAndContact()
    {
        var flight = Sample();
        Assert(AarisLeafMotion.Valid(in flight), "valid default");
        Near(AarisLeafMotion.EvaluateUnconstrained(in flight, 0), flight.origin, 0, "exact release point");
        Near(AarisLeafMotion.EvaluateUnconstrained(in flight, -1), flight.origin, 0, "negative age clamps");
        float dt = 0.0005f;
        Vector3 derivative = (AarisLeafMotion.EvaluateUnconstrained(in flight, dt) - flight.origin) / dt;
        Near(derivative, flight.initialVelocity, 0.025f, "release velocity includes branch impulse");
        flight.drag = 3.5f;
        Assert(AarisLeafMotion.TryFlatContactTime(in flight, 0.025f, out float landing), "lift root exists");
        Vector3 contact = AarisLeafMotion.EvaluateUnconstrained(in flight, landing);
        Near(contact.y, 0.025f, 0.00001f, "corrected root touches ground despite lift");
        Assert(landing > 5.4f && landing < 5.6f, "positive lift extends old five-second landing");
        flight.contactTime = landing;
        flight.contactPosition = contact;
        flight.lifetime = landing + 3;
        Near(AarisLeafMotion.Evaluate(in flight, landing + 2), contact, 0, "resting pose immutable");
        Near(AarisLeafMotion.Evaluate(in flight, 10000), contact, 0, "old age does not resume drift");
        Near(AarisLeafMotion.Evaluate(in flight, landing - 0.0001f), contact, 0.001f, "touchdown continuous");
        Assert(!AarisLeafMotion.TryFlatContactTime(in flight, 6, out _), "upward plane rejected");
        flight.terminalVelocity.y = 0;
        Assert(!AarisLeafMotion.TryFlatContactTime(in flight, 0, out _), "no downward drift rejected");
    }

    private static void TestBoundsAndEnvelope()
    {
        var random = new Random(193); // Test-local RNG; gameplay RNG untouched.
        for (int sample = 0; sample < 80; sample++)
        {
            var flight = Sample((uint)random.Next());
            flight.initialVelocity = new Vector3((float)random.NextDouble() * 24 - 12,
                (float)random.NextDouble() * 8, (float)random.NextDouble() * 24 - 12);
            flight.terminalVelocity = new Vector3((float)random.NextDouble() * 5 - 2.5f,
                -0.6f - (float)random.NextDouble(), (float)random.NextDouble() * 5 - 2.5f);
            flight.contactTime = 0.5f + (float)random.NextDouble() * 14;
            flight.contactPosition = AarisLeafMotion.EvaluateUnconstrained(in flight, flight.contactTime);
            Bounds bounds = AarisLeafMotion.ConservativeBounds(in flight);
            for (int i = 0; i <= 150; i++)
            {
                float age = flight.contactTime * i / 150;
                Vector3 actual = AarisLeafMotion.EvaluateUnconstrained(in flight, age);
                Assert(bounds.Contains(actual), "bounds include launch impulse reversal and flutter");
                var unfluttered = flight;
                unfluttered.flutterAmplitude = 0;
                Vector3 delta = actual - AarisLeafMotion.EvaluateUnconstrained(in unfluttered, age);
                Assert(delta.sqrMagnitude <= Math.Pow(AarisLeafMotion.MaxHorizontalDeviation(in flight) + 0.00001f, 2),
                    "flutter stays inside contact envelope");
                Near(delta.y, 0, 0, "horizontal flutter preserves vertical contact root");
            }
        }
        // A strong kick opposite the final wind has an interior maximum that
        // the old launch/end-only bounds fail to enclose.
        var reversed = Sample();
        reversed.initialVelocity = new Vector3(14, 0, 0);
        reversed.terminalVelocity = new Vector3(-1, -1, 0);
        reversed.contactTime = 8;
        reversed.contactPosition = AarisLeafMotion.EvaluateUnconstrained(in reversed, 8);
        Assert(AarisLeafMotion.ConservativeBounds(in reversed).Contains(
            AarisLeafMotion.EvaluateUnconstrained(in reversed, 0.8f)), "interior reversed kick in bounds");
        reversed.contactNormal = AarisLeafMotion.SafeNormal(new Vector3(0.6f, 0.8f, 0.2f));
        Bounds tilted = AarisLeafMotion.ConservativeBounds(in reversed);
        float radius = AarisLeafMotion.CardRadius(in reversed);
        for (int i = 0; i <= 60; i++)
        {
            Vector3 center = AarisLeafMotion.EvaluateUnconstrained(in reversed,
                reversed.contactTime - AarisLeafMotion.SettleSeconds * i / 60);
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 position = center + new Vector3((corner & 1) == 0 ? -radius : radius,
                    (corner & 2) == 0 ? -radius : radius, (corner & 4) == 0 ? -radius : radius);
                float below = Vector3.Dot(position - reversed.contactPosition, reversed.contactNormal);
                if (below < 0) position = position - reversed.contactNormal * below;
                Assert(tilted.Contains(position), "bounds contain final tangent-plane corner correction");
            }
        }
    }

    private static void TestWindSourceRadius()
    {
        float tangent = (float)Math.Tan(28.0 * Math.PI / 180.0);
        float phone = AarisLeafMotion.WindSourceRadius(540f * 0.8f, tangent);
        Near(phone, 12.82f, 0.02f, "low render scale suppresses distant airborne specks");
        Near(AarisLeafMotion.WindSourceRadius(864, tangent), phone * 2, 0.001f, "projection scales with height");
        Near(AarisLeafMotion.WindSourceRadius(2160, tangent), 28, 0, "grid stays bounded");
        Near(AarisLeafMotion.WindSourceRadius(180, 1f), 10, 0, "retain nearby leaves");
        Near(AarisLeafMotion.WindSourceRadius(0, 0), 10, 0, "invalid projection");
        Near(AarisLeafMotion.WindSourceRadius(float.NaN, tangent), 10, 0, "invalid render target");
    }

    private static void TestBufferAndInvalidInput()
    {
        var material = new Material();
        var buffer = new AarisLeafMotion.Buffer();
        Assert(buffer.Upload(material), "initial upload");
        Assert(material.arrays.Count == 10 && material.uploads == 10, "style and carry arrays uploaded");
        foreach (Vector4[] array in material.arrays.Values)
            Assert(array.Length == 32, "full fixed capacity established");
        Assert(!buffer.Upload(material), "clean frame does not upload");
        var flight = Sample();
        flight.touchesGround = true;
        Assert(buffer.Set(31, in flight, 10), "last slot accepted");
        buffer.Upload(material);
        Near(material.arrays[Shader.PropertyToID("_LeafLaunch")][31].w, 1f, 0f, "contact flag reaches shader");
        Vector4 heading = material.arrays[Shader.PropertyToID("_LeafHeading")][31];
        Near(new Vector3(heading.x, heading.y, heading.z), flight.flutterHeading, 0f,
            "fallback vertex path receives the certified swing plane");
        int before = material.uploads;
        buffer.SetCarry(31, new Vector3(0.3f, 0, 2), 5);
        Assert(buffer.Upload(material), "carry-only frame updates");
        Assert(material.uploads == before + 1, "carry-only frame submits one uniform array");
        Vector4 live = material.arrays[Shader.PropertyToID("_LeafCarry")][31];
        Near(new Vector3(live.x, live.y, live.z), new Vector3(0.3f, 0, 2f), 0f, "integrated carry reaches shader");
        Near(live.w, 5, 0, "local leaf age reaches shader");
        before = material.uploads;
        flight.contactTime = 5.2f;
        flight.contactPosition = new Vector3(8f, .025f, 3f);
        flight.lifetime = 8.2f;
        flight.settleDrop = .022f;
        Assert(buffer.Set(31, in flight, 5) && buffer.Upload(material), "landing changes pose");
        Assert(material.uploads == before + 5, "landing reuses the four static flight arrays");
        Near(material.arrays[Shader.PropertyToID("_LeafTerminal")][31].w, 5.2f, 0, "contact time");
        Near(material.arrays[Shader.PropertyToID("_LeafContact")][31].x, 8f, 0, "contact position");
        Near(material.arrays[Shader.PropertyToID("_LeafLaunch")][31].w, 1.022f, .00001f, "landing gap");
        before = material.uploads;
        buffer.Clear(31);
        Assert(buffer.Upload(material) && material.uploads == before + 2, "retire only lifetime and carry");
        Near(material.arrays[Shader.PropertyToID("_LeafCarry")][31].w, 0, 0, "clear resets age");
        Near(material.arrays[Shader.PropertyToID("_LeafContact")][31].w, 0, 0, "clear deactivates slot");
        buffer.Clear(31);
        buffer.Clear(30);
        Assert(!buffer.Upload(material), "repeated clear and cancelled reservation cost no upload");
        flight.origin.x = 6f;
        flight.uvRect.x = .5f;
        Assert(buffer.Set(31, in flight, 0) && buffer.Upload(material), "slot reusable");
        Near(material.arrays[Shader.PropertyToID("_LeafUV")][31].x, .5f, 0, "reuse updates the atlas tile");
        Near(material.arrays[Shader.PropertyToID("_LeafOrigin")][31].x, 6, 0, "new style replaces inactive data");
        Near(material.arrays[Shader.PropertyToID("_LeafContact")][31].w, flight.lifetime, 0, "reuse restores lifetime");
        before = material.uploads;
        flight.origin.x = float.NaN;
        Assert(!buffer.Set(31, in flight, 0) && buffer.Upload(material) && material.uploads == before + 1,
            "invalid replacement hides slot with just lifetime");
        Near(material.arrays[Shader.PropertyToID("_LeafContact")][31].w, 0, 0, "invalid reuse cannot draw");
        Assert(!buffer.Set(0, in flight, 0), "NaN cannot reach GPU");
        flight = Sample();
        flight.initialVelocity.x = float.MaxValue;
        Assert(!AarisLeafMotion.Valid(in flight), "overflowing impulse cannot reach GPU");
        flight = Sample();
        flight.contactTime = float.PositiveInfinity;
        Assert(!AarisLeafMotion.Valid(in flight), "infinite contact rejected");
        flight = Sample();
        flight.uvRect = new Vector4(0.9f, 0, 0.3f, 0.2f);
        Assert(!AarisLeafMotion.Valid(in flight), "atlas overrun rejected");
        flight = Sample();
        flight.sourceNormal = Vector3.zero;
        Assert(buffer.Set(0, in flight, 0), "zero normal gets finite fallback");
        buffer.Upload(material);
        Near(material.arrays[Shader.PropertyToID("_LeafLaunch")][0].y, 1, 0, "normal fallback is unit up");
    }

    private static void TestRivalSegments()
    {
        Vector3 eye = new Vector3(413, 23, -602);
        for (int i = 0; i < 180; i++)
        {
            float bearing = i * 0.034906585f;
            Vector3 forward = new Vector3(Mathf.Cos(bearing), 0f, Mathf.Sin(bearing));
            Vector3 start = eye - forward * 60f;
            Assert(AarisLeafMotion.ClipRivalSegment(start, eye + forward * 60f, eye,
                out Vector3 clipped, out Vector3 direction, out float span), "crossing segment retained");
            Near(clipped, eye - forward * 16f, 0.0002f, "camera sphere entry");
            Near(direction, forward, 0.00001f, "physical shot direction preserved");
            Near(span, 32f, 0.0002f, "index lookup spans only the local diameter");
            Vector3 firstHit = eye - forward * 5f;
            Assert(AarisLeafMotion.ClipRivalSegment(start, firstHit, eye, out clipped, out direction, out span),
                "first collision inside camera sphere");
            Near(clipped + direction * span, firstHit - forward * 0.1f, 0.0002f,
                "foliage probe stops before gameplay hit");
            Assert(!AarisLeafMotion.ClipRivalSegment(start, eye - forward * 20, eye, out _, out _, out _),
                "first hit before sphere rejected");
            Vector3 above = Vector3.up * 17f;
            Assert(!AarisLeafMotion.ClipRivalSegment(start + above, eye + above + forward * 30f,
                eye, out _, out _, out _), "overhead shot rejected");
        }
        Assert(!AarisLeafMotion.ClipRivalSegment(eye, eye, eye, out _, out _, out _), "point rejected");
        Assert(!AarisLeafMotion.ClipRivalSegment(eye, new Vector3(float.NaN, 0, 0), eye,
            out _, out _, out _), "invalid segment rejected");
        Vector3 extreme = new Vector3(float.MaxValue, 0f, 0f);
        Assert(!AarisLeafMotion.ClipRivalSegment(extreme, extreme + Vector3.forward, extreme * -1f,
            out _, out _, out _), "finite camera subtraction overflow rejected");
    }

    private static void TestFlutterHeading()
    {
        // The shipping drag path uses a vertical terminal velocity; mean wind
        // is integrated separately. Changing only the release heading must
        // rotate the whole horizontal sway without changing the vertical path.
        var east = AarisLeafMotion.Create(Vector3.zero, Vector3.zero, new Vector3(0, -1, 0),
            Vector3.up, new Vector4(0, 0, 1, 1), 0x840000, releaseDirection: Vector3.right);
        var north = AarisLeafMotion.Create(Vector3.zero, Vector3.zero, new Vector3(0, -1, 0),
            Vector3.up, new Vector4(0, 0, 1, 1), 0x840000, releaseDirection: Vector3.forward);
        Near(north.flutterHeading, Vector3.forward, 0, "north release heading retained");
        float widest = 0f;
        for (int frame = 0; frame <= 360; frame++)
        {
            float age = frame / 60f;
            Vector3 p = AarisLeafMotion.EvaluateUnconstrained(in east, age);
            Vector3 q = AarisLeafMotion.EvaluateUnconstrained(in north, age);
            Near(q, new Vector3(-p.z, p.y, p.x), 0.00001f, "quarter turn rotates the visible swing");
            widest = Mathf.Max(widest, Mathf.Abs(p.z));
        }
        Assert(widest > 0.2f, "exercise visible cross-wind glide");
    }

    private static void TestLiveCarry()
    {
        var flight = Sample();
        flight.terminalVelocity.x = flight.terminalVelocity.z = 0f;
        var carry = new AarisLeafMotion.Carry();
        Vector3 wind = new Vector3(1.35f, 0, 0);
        for (int i = 0; i < 120; i++) AarisLeafMotion.Advect(ref carry, wind, flight.drag, 1f / 60f);
        Assert(carry.offset.x > 2.10f, "two seconds of eastward carry");
        Near(carry.offset.z, 0, 0, "eastward wind leaves Z unchanged");
        Vector3 beforeTurn = carry.offset;
        Vector3 velocity = carry.velocity;
        wind = new Vector3(0, 0, -1.35f);
        AarisLeafMotion.Advect(ref carry, wind, flight.drag, 0);
        Near(carry.offset, beforeTurn, 0, "retarget keeps position");
        Near(carry.velocity, velocity, 0, "retarget keeps velocity");
        for (int i = 0; i < 120; i++) AarisLeafMotion.Advect(ref carry, wind, flight.drag, 1f / 60f);
        Assert(carry.offset.z < -2.10f && carry.velocity.z < -1.34f, "live arc follows new wind heading");
        Assert(carry.offset.x > beforeTurn.x && carry.velocity.x < 0.005f,
            "old velocity decays instead of teleporting");
        var slowerFrames = new AarisLeafMotion.Carry();
        for (int i = 0; i < 60; i++) AarisLeafMotion.Advect(ref slowerFrames, new Vector3(1.35f, 0, 0), flight.drag, 1f / 30f);
        for (int i = 0; i < 60; i++) AarisLeafMotion.Advect(ref slowerFrames, wind, flight.drag, 1f / 30f);
        Near(carry.offset, slowerFrames.offset, 0.00003f, "30 and 60 Hz drag integration");
        AarisLeafMotion.Advect(ref carry, wind, flight.drag, AarisLandscapeWind.SafeStep(1f));
        AarisLeafMotion.Advect(ref carry, new Vector3(float.NaN, 0, 0), flight.drag, 1f / 30f);
        Assert(AarisLeafMotion.Finite(carry.offset) && AarisLeafMotion.Finite(carry.velocity), "hitch and invalid wind remain finite");
        Assert(flight.size >= 0.12f && flight.size <= 0.20f, "leaf stays within realistic scale");
    }

    private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static void Fixtures()
    {
        var random = new Random(853);
        for (int i = 0; i < 400; i++)
        {
            var f = Sample((uint)random.Next());
            f.origin = new Vector3((float)random.NextDouble() * 2000 - 1000,
                (float)random.NextDouble() * 40, (float)random.NextDouble() * 2000 - 1000);
            f.initialVelocity = new Vector3((float)random.NextDouble() * 18 - 9,
                (float)random.NextDouble() * 4, (float)random.NextDouble() * 18 - 9);
            float bearing = (float)random.NextDouble() * 6.2831853f;
            f.flutterHeading = new Vector3(Mathf.Cos(bearing), 0, Mathf.Sin(bearing));
            if (i % 10 == 0) f.terminalVelocity.x = f.terminalVelocity.z = 0;
            float t = i % 20 == 0 ? 0 : (float)random.NextDouble() * 22;
            Vector3 p = AarisLeafMotion.EvaluateUnconstrained(in f, t);
            float[] values = {f.origin.x,f.origin.y,f.origin.z,f.initialVelocity.x,f.initialVelocity.y,f.initialVelocity.z,
                f.terminalVelocity.x,f.terminalVelocity.y,f.terminalVelocity.z,f.drag,f.seed,f.flutterAmplitude,
                f.flutterFrequency,f.aspect,f.flutterHeading.x,f.flutterHeading.z,t,p.x,p.y,p.z};
            Console.WriteLine(string.Join(" ", Array.ConvertAll(values, F)));
        }
    }

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--fixtures") { Fixtures(); return 0; }
        TestReleaseAndContact();
        TestBoundsAndEnvelope();
        TestWindSourceRadius();
        TestBufferAndInvalidInput();
        TestRivalSegments();
        TestFlutterHeading();
        TestLiveCarry();
        FoliageReactionTests.Run();
        LivingWindTests.Run();
        Console.WriteLine("AARIS_LEAF_MOTION_CS_PASS assertions=" + checks);
        return 0;
    }
}
