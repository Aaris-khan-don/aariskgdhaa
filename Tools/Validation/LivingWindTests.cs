using System;
using System.IO;
using Aaris.MapReview;
using UnityEngine;

internal static class LivingWindTests
{
    private const int SlotCount = 4096;
    private static readonly int ClockId = Shader.PropertyToID("_AarisLandscapeWindClock");
    private static readonly int TravelId = Shader.PropertyToID("_AarisWindTravel");
    private static readonly int DirectionId = Shader.PropertyToID("_WindDir");
    private static int checks;

    internal static void Run()
    {
        TestFrontTravel();
        TestClock();
        TestAuthoredWeatherChange();
        TestRustleIndex();
        TestAudioAssets();
        Console.WriteLine("AARIS_LIVING_WIND_CS_PASS assertions=" + checks);
    }

    private static void Assert(bool condition, string name)
    {
        checks++;
        if (!condition) throw new Exception("Living wind: " + name);
    }

    private static void Near(float expected, float actual, float tolerance, string name) =>
        Assert(Math.Abs(expected - actual) <= tolerance, name);

    private static void Same(Vector4 expected, Vector4 actual, string name)
    {
        Near(expected.x, actual.x, 0f, name);
        Near(expected.y, actual.y, 0f, name);
        Near(expected.z, actual.z, 0f, name);
        Near(expected.w, actual.w, 0f, name);
    }

    private static float Pulse(float coordinate, int slot, float fraction)
    {
        int increment = (int)Math.Floor(fraction);
        return AarisLandscapeWind.Gust(coordinate, slot + increment, fraction - increment);
    }

    private static void TestFrontTravel()
    {
        // The front should reach the downstream point one quarter-cycle later.
        // Exercise real pulse shoulders, negative coordinates and the slot wrap.
        float[] coordinates = {-819.75f, -20.25f, 0.25f, 18.75f, 512.25f};
        float largestStagger = 0f;
        foreach (float coordinate in coordinates)
        {
            for (int frame = 0; frame < 1024; frame++)
            {
                int slot = 4093 + frame / 128;
                float age = (frame % 128) / 128f;
                float near = Pulse(coordinate, slot, age);
                float far = Pulse(coordinate + 12.5f, slot, age);
                Assert(near >= 0f && near <= 1f, "gust outside normalized pressure range");
                Near(near, Pulse(coordinate + 12.5f, slot, age + 0.25f), 0.0001f,
                    "front did not arrive downstream at the matching phase");
                Near(near, Pulse(coordinate, slot - SlotCount, age), 0.0001f,
                    "gust changed when the wrapped slot repeated");
                largestStagger = Math.Max(largestStagger, Math.Abs(near - far));

                var point = new Vector3(coordinate + 19f, 20f, coordinate);
                var travel = new Vector4(slot + 3, age, slot, age);
                float xFront = Pulse(point.x, slot + 3, age);
                float zFront = near;
                float blend = AarisLandscapeWind.BlendGust(point, new Vector3(0.6f, 0f, 0.8f), travel);
                Near(xFront, AarisLandscapeWind.BlendGust(point, Vector3.right, travel), 0.000001f,
                    "eastbound wind sampled the wrong front");
                Near(zFront, AarisLandscapeWind.BlendGust(point, Vector3.forward, travel), 0.000001f,
                    "northbound wind sampled the wrong front");
                Near(xFront * 0.36f + zFront * 0.64f, blend, 0.000001f,
                    "diagonal heading did not blend both fronts");
            }
        }
        Assert(largestStagger > 0.45f, "separate world positions never receive separated gusts");
        foreach (float coordinate in coordinates)
        {
            Near(Pulse(coordinate, SlotCount - 1, 0.99999f), Pulse(coordinate, 0, 0f), 0.00025f,
                "slot wrap jumped at a visible gust shoulder");
        }
    }

    private static double SlotDelta(float beforeWhole, float beforePart, float afterWhole, float afterPart)
    {
        double delta = (double)afterWhole - beforeWhole + afterPart - beforePart;
        return delta - Math.Round(delta / SlotCount) * SlotCount;
    }

    private static void TestClock()
    {
        var zone = new WindZone { windMain = 0.22f };
        // Start westbound so X crosses from slot 0 back to slot 4095.
        zone.transform.forward = new Vector3(-1f, 0f, 0f);
        var wind = new AarisLandscapeWind(zone);
        wind.Enable();
        var point = new Vector3(-30.25f, 600f, 74.5f);
        Vector3 first = wind.Direction;
        float maximumTurn = 0f;
        float maximumGustDelta = 0f;
        bool wrapped = false;
        double elapsed = 0d;
        int frame = 0;
        Vector4 previousTravel = Shader.GetGlobalVector(TravelId);
        float previousGust = wind.Sample(point);

        while (elapsed < 1800d)
        {
            float dt = frame++ % 2 == 0 ? 1f / 30f : 1f / 60f;
            wind.Advance(dt);
            elapsed += dt;
            Vector4 travel = Shader.GetGlobalVector(TravelId);
            Vector4 clock = Shader.GetGlobalVector(ClockId);
            Vector4 heading = Shader.GetGlobalVector(DirectionId);
            Vector3 direction = wind.Direction;
            float gust = wind.Sample(point);
            Assert(travel.x >= 0f && travel.x < SlotCount && travel.z >= 0f && travel.z < SlotCount &&
                travel.y >= 0f && travel.y <= 1f && travel.w >= 0f && travel.w <= 1f,
                "split clock left representable slots");
            Assert(clock.x >= 0f && clock.x <= 1f && clock.y >= 0f && clock.y <= 1f,
                "canopy or flutter phase lost its bounded cycle");
            Near(1f, direction.sqrMagnitude, 0.000003f, "weather heading lost normalization");
            Near(direction.x, heading.x, 0f, "shader and CPU wind X disagree");
            Near(direction.z, heading.z, 0f, "shader and CPU wind Z disagree");
            Near(gust, AarisLandscapeWind.BlendGust(point, new Vector3(heading.x, heading.y, heading.z), travel),
                0f, "listener used a different gust than the published shader state");
            double dx = SlotDelta(previousTravel.x, previousTravel.y, travel.x, travel.y);
            double dz = SlotDelta(previousTravel.z, previousTravel.w, travel.z, travel.w);
            Assert(Math.Abs(dx) <= dt * 0.1d + 0.000001d && Math.Abs(dz) <= dt * 0.1d + 0.000001d,
                "phase speed rewrote prior travel");
            Assert(gust >= 0f && gust <= 1f, "weather signal became nonfinite or out of range");
            wrapped |= previousTravel.x < 10f && travel.x > SlotCount - 10f;
            maximumTurn = Math.Max(maximumTurn, (direction - first).sqrMagnitude);
            maximumGustDelta = Math.Max(maximumGustDelta, Math.Abs(gust - previousGust));
            previousTravel = travel;
            previousGust = gust;
        }

        Assert(wrapped, "test missed backward slot wrap");
        Assert(maximumTurn > 0.20f, "wind direction stayed fixed during the match");
        Assert(maximumGustDelta < 0.13f, "gust envelope stepped during the long run");
        var pausedClock = Shader.GetGlobalVector(ClockId);
        var pausedTravel = Shader.GetGlobalVector(TravelId);
        var pausedDirection = Shader.GetGlobalVector(DirectionId);
        foreach (float dt in new[] {0f, -0.5f, float.NaN, float.PositiveInfinity, float.NegativeInfinity})
        {
            wind.Advance(dt);
            Same(pausedClock, Shader.GetGlobalVector(ClockId), "invalid or paused dt moved wind phase");
            Same(pausedTravel, Shader.GetGlobalVector(TravelId), "invalid or paused dt moved travel");
            Same(pausedDirection, Shader.GetGlobalVector(DirectionId), "invalid or paused dt moved heading");
        }

        wind.Advance(1f);
        Vector4 afterHitch = Shader.GetGlobalVector(TravelId);
        Assert(Math.Abs(SlotDelta(pausedTravel.x, pausedTravel.y, afterHitch.x, afterHitch.y)) < 0.009d &&
            Math.Abs(SlotDelta(pausedTravel.z, pausedTravel.w, afterHitch.z, afterHitch.w)) < 0.009d,
            "one-second lag jumped a weather front");
        Vector3 carry = wind.CarryVelocity(point);
        Assert(carry.sqrMagnitude > 0f && carry.sqrMagnitude <= 1.65f * 1.65f + 0.00001f,
            "leaf carry escaped the authored speed cap");
        Assert(Vector3.Dot(carry, wind.Direction) > 0f, "leaf carry opposes live wind");
        Near(0f, wind.Sample(new Vector3(float.NaN, 0f, 0f)), 0f, "NaN position entered the gust field");

        zone.windMain = float.PositiveInfinity;
        wind.Advance(1f / 30f);
        Assert(!wind.IsBlowing && wind.CarryVelocity(point).sqrMagnitude == 0f,
            "invalid WindZone strength produced carry");
        zone.windMain = 0.22f;
        wind.Advance(1f / 30f);
        Assert(wind.IsBlowing, "restored WindZone failed to resume");
        wind.Disable();
        Assert(AarisLandscapeWind.Active == null, "scene unload retained the weather owner");
        Same(Vector4.zero, Shader.GetGlobalVector(ClockId), "scene unload retained shader clock");
        Same(Vector4.zero, Shader.GetGlobalVector(TravelId), "scene unload retained shader travel");
        Same(Vector4.zero, Shader.GetGlobalVector(DirectionId), "scene unload retained shader heading");

        var replacement = new AarisLandscapeWind(new WindZone { windMain = 0.22f });
        replacement.Enable();
        wind.Disable();
        Assert(AarisLandscapeWind.Active == replacement && replacement.IsBlowing,
            "late teardown of a previous scene disabled current weather");
        replacement.Disable();
        Console.WriteLine("AARIS_WIND_MATCH_PASS simulated_seconds=1800 frames=" + frame);
    }

    private static void TestAuthoredWeatherChange()
    {
        var zone = new WindZone { windMain = 0.22f };
        var wind = new AarisLandscapeWind(zone);
        wind.Enable();
        var origin = new Vector3(19f, 4f, -24f);
        var crown = origin + new Vector3(2f, 9f, 0f);
        Vector3 direction = wind.Direction;
        float strength = wind.Strength;
        zone.windMain = 0.44f;
        zone.transform.forward = new Vector3(0f, 0f, -1f);
        wind.Advance(0f);
        Near(strength, wind.Strength, 0f, "weather retarget changed strength while paused");
        Near(0f, (wind.Direction - direction).magnitude, 0f, "weather retarget changed heading while paused");

        Vector3 position = wind.CanopyDisplacement(crown, origin, 10f);
        for (int frame = 0; frame < 600; frame++)
        {
            const float dt = 1f / 60f;
            wind.Advance(dt);
            Assert(Math.Abs(wind.Strength - strength) <= 0.015f, "authored gust jumped in strength");
            Assert((wind.Direction - direction).sqrMagnitude < 0.0001f, "authored turn jumped in heading");
            Vector3 moved = wind.CanopyDisplacement(crown, origin, 10f);
            Assert((moved - position).sqrMagnitude < 0.0004f, "crown snapped after a weather retarget");
            Vector3 root = origin + new Vector3(0f, 1.49f, 0f);
            Near(0f, wind.CanopyDisplacement(root, origin, 10f).sqrMagnitude, 0f, "wind moved the lowest 15 percent");
            strength = wind.Strength;
            direction = wind.Direction;
            position = moved;
        }
        Near(2f, strength, 0.000001f, "authored gust missed its target");
        Assert(direction.z < -0.9f, "opposing heading failed to converge");
        zone.windMain = 0f;
        for (int frame = 0; frame < 180; frame++) wind.Advance(1f / 60f);
        Assert(!wind.IsBlowing && wind.CarryVelocity(crown).sqrMagnitude == 0f, "calm weather retained wind");
        wind.Disable();
        Console.WriteLine("AARIS_WIND_RETARGET_PASS opposite_heading=1 root_lock=1 paused=1");
    }

    private static short[] ReadPcm(string clip, out int rate)
    {
        string path = Path.Combine("Assets", "Resources", "SFX", clip + ".wav");
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            Assert(reader.ReadUInt32() == 0x46464952u, clip + " missing RIFF header");
            reader.ReadUInt32();
            Assert(reader.ReadUInt32() == 0x45564157u, clip + " missing WAVE header");
            rate = 0;
            short[] samples = null;
            while (reader.BaseStream.Length - reader.BaseStream.Position >= 8)
            {
                uint type = reader.ReadUInt32();
                uint size = reader.ReadUInt32();
                long next = reader.BaseStream.Position + size + (size & 1u);
                Assert(next <= reader.BaseStream.Length, clip + " truncated WAV chunk");
                if (type == 0x20746D66u)
                {
                    Assert(size >= 16 && reader.ReadUInt16() == 1 && reader.ReadUInt16() == 1,
                        clip + " is not mono PCM");
                    rate = reader.ReadInt32();
                    reader.ReadUInt32();
                    Assert(reader.ReadUInt16() == 2 && reader.ReadUInt16() == 16, clip + " is not 16-bit PCM");
                }
                else if (type == 0x61746164u)
                {
                    Assert((size & 1u) == 0, clip + " contains partial PCM samples");
                    samples = new short[size / 2];
                    for (int i = 0; i < samples.Length; i++) samples[i] = reader.ReadInt16();
                }
                reader.BaseStream.Position = next;
            }
            Assert(rate >= 16000 && rate <= 48000 && samples != null && samples.Length >= rate / 2,
                clip + " is missing a playable signal");
            return samples;
        }
    }

    private static double Rms(short[] samples, int start, int count)
    {
        double energy = 0d;
        for (int i = start; i < start + count; i++) energy += (double)samples[i] * samples[i];
        return Math.Sqrt(energy / count);
    }

    private static void CheckLoop(string clip)
    {
        short[] samples = ReadPcm(clip, out _);
        int peak = Math.Abs((int)samples[0]);
        var steps = new int[samples.Length - 1];
        for (int i = 1; i < samples.Length; i++)
        {
            peak = Math.Max(peak, Math.Abs((int)samples[i]));
            steps[i - 1] = Math.Abs(samples[i] - samples[i - 1]);
        }
        Array.Sort(steps);
        int seam = Math.Abs(samples[0] - samples[samples.Length - 1]);
        Assert(peak < short.MaxValue && Rms(samples, 0, samples.Length) > 500d,
            clip + " is silent or clipped");
        Assert(seam <= steps[(steps.Length - 1) * 95 / 100],
            clip + " has a wrap discontinuity above ordinary adjacent samples");
        Console.WriteLine("AARIS_AUDIO_PCM_LOOP_PASS clip=" + clip + " wrap_q16=" + seam);
    }

    // Deliberately ignore the grid. Recompute the original mix in bake order
    // so a missing neighbour or a reordered contribution changes this oracle.
    private static void CheckRustleAt(AarisWindTreeIndex index, AarisLandscapeWind wind,
        byte[] data, int records, Vector3 ear)
    {
        float sum = 0f, loudest = 0f;
        Vector3 weighted = Vector3.zero;
        for (int at = records; at < data.Length; at += AarisWindTreeIndex.RecordSize)
        {
            var tree = new Vector3(BitConverter.ToSingle(data, at),
                (BitConverter.ToInt16(data, at + 8) + data[at + 10]) / 16f,
                BitConverter.ToSingle(data, at + 4));
            Vector3 d = tree - ear;
            float weight = 1f - (d.x * d.x + d.z * d.z + .45f * d.y * d.y) * (1f / 144f);
            if (weight <= 0f) continue;
            float energy = Mathf.Min(wind.Strength, 1.35f) * (.26f + .74f * wind.Sample(tree));
            float voice = energy * weight * weight * (data[at + 11] * (1f / 255f));
            sum += voice;
            loudest = Mathf.Max(loudest, voice);
            weighted += tree * voice;
        }
        float expected = sum <= .0001f ? 0f : Mathf.Clamp01(loudest + (sum - loudest) * .28f);
        Vector3 centre = sum <= .0001f ? ear : weighted / sum;
        float actual = index.Sample(wind, ear, out Vector3 emitter);
        Assert(actual == expected && emitter.x == centre.x && emitter.y == centre.y &&
            emitter.z == centre.z, "listener mix differs from all-tree reference");
    }

    private static void TestRustleIndex()
    {
        byte[] data = File.ReadAllBytes("Assets/Resources/SFX/forest_rustle_trees.bytes");
        var asset = new TextAsset(data);
        var index = AarisWindTreeIndex.Read(asset);
        Assert(index != null, "baked forest index rejected");
        int count = BitConverter.ToUInt16(data, 12);
        int records = data.Length - count * AarisWindTreeIndex.RecordSize;
        var wind = new AarisLandscapeWind(new WindZone { windMain = .22f });
        wind.Enable();
        for (int i = 0; i < count; i++)
        {
            int at = records + i * AarisWindTreeIndex.RecordSize;
            var ear = new Vector3(BitConverter.ToSingle(data, at),
                (BitConverter.ToInt16(data, at + 8) + data[at + 10]) / 16f,
                BitConverter.ToSingle(data, at + 4));
            Assert(index.Sample(wind, ear, out _) > 0f, "silent tree at record " + i);
        }
        // Sample real groves on both sides of the island. Include the
        // listener positions just either side of the 12 m support boundary.
        int probes = 0;
        foreach (float offset in new[] { -12.001f, -12f, -11.999f, 0f, 11.999f, 12f, 12.001f })
        for (int i = 0; i < 24; ++i)
        {
            int at = records + (i * (count - 1) / 23) * AarisWindTreeIndex.RecordSize;
            var ear = new Vector3(BitConverter.ToSingle(data, at),
                (BitConverter.ToInt16(data, at + 8) + data[at + 10]) / 16f,
                BitConverter.ToSingle(data, at + 4));
            wind.Advance(1f / 30f);
            CheckRustleAt(index, wind, data, records, ear + Vector3.right * offset);
            CheckRustleAt(index, wind, data, records, ear + Vector3.forward * offset);
            probes += 2;
        }
        Console.WriteLine("FOREST_MIX_PASS trees=" + count + " probes=" + probes);
        wind.Disable();

        // Corrupt only the high byte, including the terminal cell sentinel.
        foreach (int at in new[] { AarisWindTreeIndex.HeaderSize + 1, records - 1 })
        {
            data[at] ^= 1;
            Assert(AarisWindTreeIndex.Read(asset) == null, "invalid forest offset accepted");
            data[at] ^= 1;
        }
    }

    private static void TestAudioAssets()
    {
        CheckLoop("forest_air_loop");
        CheckLoop("forest_rustle_loop");
        CheckLoop("wind_rush_loop");
        short[] blast = ReadPcm("grenade_boom", out int rate);
        int window = rate / 40;
        double attack = Rms(blast, 0, window);
        double tail = Rms(blast, blast.Length - window, window);
        Assert(attack > 2000d, "grenade sound does not begin in the first 25 milliseconds");
        Assert(tail < attack * 0.025d, "grenade sound cuts off before the decay");
        Console.WriteLine("AARIS_AUDIO_PCM_BOOM_PASS onset_window_ms=25");
    }
}
