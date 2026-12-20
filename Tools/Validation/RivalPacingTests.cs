#if UNITY_ANDROID && !UNITY_EDITOR
// Production heap, warp handling, turn deadlines and waypoint selection.
// Cost and positions are explicit fixture inputs, independent of host speed.
internal sealed class RivalPacingTests
{
    const int RivalCount = 100;
    const float VirtualGroundClearance = .08f;
    static int firstSlot, turns, probes;
    static float turnMs, probeMs;
    static class Time { internal static int frameCount; internal static float smoothDeltaTime, time; }
    static class AarisMobileStreamingFrameGate
    {
        internal static bool constrained, temporary;
        internal static bool SeverePhysicsCatchup, IsInteractionFrame;
        internal static bool LateFrameBusy;
        internal static bool PaceOptionalWork => constrained || temporary;
        internal static long Timestamp() => 0;
        internal static float ElapsedMs(long start) => turns * turnMs + probes * probeMs;
    }
    static class Mathf
    {
        internal static int Min(int a, int b) => Math.Min(a, b);
        internal static int CeilToInt(float n) => (int)Math.Ceiling(n);
        internal static float Clamp(float n, float a, float b) => Math.Max(a, Math.Min(n, b));
        internal static float Floor(float n) => (float)Math.Floor(n);
        internal static float Abs(float n) => Math.Abs(n);
        internal static float Cos(float n) => (float)Math.Cos(n);
        internal static float Sin(float n) => (float)Math.Sin(n);
    }
    struct Quaternion { internal static readonly Quaternion identity = default; }
    internal struct Vector3
    {
        internal float x, y, z;
        internal Vector3(float x, float y, float z) { this.x=x; this.y=y; this.z=z; }
        internal static readonly Vector3 zero = default, up = new Vector3(0,1,0);
        internal float sqrMagnitude => x*x+y*y+z*z;
        internal float magnitude => (float)Math.Sqrt(sqrMagnitude);
        internal static float Dot(Vector3 a, Vector3 b) => a.x*b.x + a.y*b.y + a.z*b.z;
        internal static Vector3 Cross(Vector3 a, Vector3 b) =>
            new Vector3(a.y*b.z-a.z*b.y, a.z*b.x-a.x*b.z, a.x*b.y-a.y*b.x);
        public static bool operator ==(Vector3 a, Vector3 b) => (a-b).sqrMagnitude < 1e-10f;
        public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
        public override bool Equals(object o) => o is Vector3 v && x == v.x && y == v.y && z == v.z;
        public override int GetHashCode() => x.GetHashCode() ^ y.GetHashCode() ^ z.GetHashCode();
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);
        public static Vector3 operator *(Vector3 a, float b) => new Vector3(a.x*b,a.y*b,a.z*b);
    }

    internal sealed class AarisOfflineRival
    {
        internal const float MaximumSightRange = 86f, PlayerThreatBroadphaseRange = 92f;
        internal AarisOfflineRival transform => this;
        internal Vector3 position;
        internal bool HasVisibleBody, clear;
        internal void RecheckPlayerSoon(float now) { }
        internal bool HasPlayerSightForSelection() { threatChecks++; return clear; }
        const float FarSimulationDistance = 90f, FarSimulationInterval = .35f;
        internal int slot, count;
        internal bool IsAlive = true;
        internal float farSimulationPhase, nextFarSimulation, probeAt = float.PositiveInfinity;
        internal float NextDormantWakeTime => Math.Min(probeAt, nextFarSimulation);
        internal void ForceDormantProximityProbe() { probeAt = 0; }
        /* BUDGET */
        internal void TickDormantFromDirector(float now, Vector3 playerPosition)
        {
            if (turns + probes == 0) firstSlot = slot;
            probeAt = float.PositiveInfinity;
            if (!DormantSimulationDue(now)) { probes++; return; }
            turns++;
            count++;
            /* NEXT_TURN */
        }
    }
    readonly AarisOfflineRival[] rivals = new AarisOfflineRival[RivalCount];
    readonly Vector3[] rivalSpatialPositions = new Vector3[RivalCount];
    readonly bool[] rivalSpatialRegistered = new bool[RivalCount];
    static int threatChecks;
    readonly AarisOfflineRival player = new AarisOfflineRival();
    bool HasPotentialPlayerAttacker() => true;
    /* RIG_ADMISSION */
    /* THREAT_STATE */
    void RefreshPlayerAttackers() { /* THREAT_SCAN */ }
    /* SEARCH */
    /* FOOTWORK */
    /* HEAP */
    /* SIGHT_TURNS */
    void TickDormantRivals(float now, Vector3 playerPosition) { /* SWEEP */ }

    RivalPacingTests(bool wave)
    {
        nearbyColliders = this;
        for (int i = 0; i < RivalCount; i++)
        {
            float phase = i * (.35f / RivalCount);
            rivals[i] = new AarisOfflineRival {
                slot = i, farSimulationPhase = phase, nextFarSimulation = wave ? 0f : phase
            };
            RegisterDormantRival(i, rivals[i], true);
            rivalSpatialRegistered[i] = true;
            rivalSpatialPositions[i] = new Vector3(200, 0, 0);
        }
    }
    void Step(float now, int fps)
    {
        Time.smoothDeltaTime = 1f / fps;
        Time.frameCount++;
        turns = probes = 0;
        TickDormantRivals(now, default);
        Check(dormantRivalHeapCount == RivalCount, "lost or duplicated sleeper");
    }
    static void Check(bool pass, string why) { if (!pass) throw new Exception(why); }

    static void Replay(int fps, int limit)
    {
        var r = new RivalPacingTests(false);
        float now = 0;
        int peak = 0;
        for (int f = 1; f <= fps * 20; f++)
        {
            now += 1f / fps;
            if (f == fps * 5) now += .1f;
            r.Step(now, fps);
            peak = Math.Max(peak, turns);
            Check(turns <= limit, "catch-up spike at " + fps);
        }
        foreach (var bot in r.rivals)
            Check(bot.count >= 57 && bot.count <= 58, "missed steady turn at " + fps);
        Console.WriteLine("RIVAL_PACING hz=" + fps + " peak=" + peak + " actors=100");
    }

    readonly RivalPacingTests nearbyColliders;
    readonly RivalPacingTests tacticalAirdrop = null;
    bool AttractsRivals => false;
    bool HasLoot => false;
    Vector3 LandingPosition => default;
    bool blocked;
    int grounds;
    bool TryVirtualGround(float x, float z, out float y) { grounds++; y = 0; return true; }
    bool IsRivalSpaceClear(Vector3 p, int i, float radius) => true;
    bool HasPotentialInactiveObstacle(Vector3 p, Vector3 h, Quaternion q, bool includeActive) =>
        !includeActive || blocked;
    static float HorizontalDistanceSquared(Vector3 a, Vector3 b) { /* DISTANCE */ }
    /* PATROL_STATE */
    /* PATROL */

    void TestPatrol()
    {
        var home = new Vector3(100, .08f, 200);
        for (int i = 0; i < 3; i++)
        {
            strategicUntil[i] = 45;
            strategicKinds[i] = (byte)(i == 2 ? 3 : 2);
            compoundPatrols[i] = new CompoundPatrol { anchor = home };
            strategicWaypoints[i] = rivalSpatialPositions[i] = home;
            Check(TryGetStrategicWaypoint(i, 1, out var start) &&
                HorizontalDistanceSquared(start, home) == 0, "arrival pause");
        }
        Check(grounds == 0, "arrival queried terrain");
        blocked = true;
        TryGetStrategicWaypoint(0, 4, out var rejected);
        Check(grounds == 1 && HorizontalDistanceSquared(home, rejected) == 0, "blocked goal");
        TryGetStrategicWaypoint(1, 4, out _);
        Check(grounds == 1, "two patrol probes in a frame");
        Time.frameCount++;
        blocked = false;
        TryGetStrategicWaypoint(0, 4.1f, out _);
        Check(grounds == 1, "busy retry");
        TryGetStrategicWaypoint(1, 4.1f, out var leg);
        Check(grounds == 2 && Math.Abs(HorizontalDistanceSquared(leg, home)-100) < .01f, "stationary patrol");
        Time.frameCount++;
        TryGetStrategicWaypoint(2, 8, out var supply);
        Check(grounds == 2 && HorizontalDistanceSquared(supply, home) == 0, "redirected supply");
        Check(!TryGetStrategicWaypoint(1, 45, out _), "extended order");
    }

    void TestSightTurns(int fps, int limit)
    {
        ResetSightTurns();
        Time.smoothDeltaTime = 1f / fps;
        var served = new int[RivalCount];
        // The first actor keeps asking. Reverse the order every frame to
        // expose policies that just service the first few Unity callbacks.
        int frames = (RivalCount + limit - 1) / limit;
        for (int f = 0; f < frames * 4; f++)
        {
            Time.frameCount++;
            int admitted = 0;
            for (int i = 0; i < RivalCount; i++)
            {
                int slot = f % 2 == 0 ? i : RivalCount - 1 - i;
                if (!TryBeginSightSearch(slot)) continue;
                admitted++;
                served[slot]++;
                Check(!TryBeginSightSearch(slot), "same-frame double sight search");
            }
            Check(admitted == limit && sightWaiters.Count == RivalCount - limit,
                "lost, duplicate, or excess sight turn");
            if (f == frames - 1)
                foreach (int n in served) Check(n > 0, "initial sight starvation");
        }
        foreach (int n in served) Check(n >= 4, "repeat sight starvation");
        Time.frameCount += 3;
        Check(TryBeginSightSearch(99) && sightWaiters.Count == 0, "abandoned queue held frame");
        ResetSightTurns();
        Check(TryBeginSightSearch(99), "previous match held slot");
        Console.WriteLine("RIVAL_SIGHT hz=" + fps + " limit=" + limit + " actors=100");
    }

    void TestBlockedSearches(int fps, int limit)
    {
        ResetSightTurns();
        Time.smoothDeltaTime = 1f / fps;
        int frames = (RivalCount + limit - 1) / limit;
        var served = new int[RivalCount];
        for (int n = 0; n < frames * 3; n++)
        {
            Time.frameCount++;
            int admitted = 0;
            for (int i = 0; i < RivalCount; i++)
            {
                int slot = (n * 17 + i) % RivalCount;
                if (!TryBeginAlternativeSearch(slot)) continue;
                served[slot]++;
                admitted++;
                Check(!TryBeginAlternativeSearch(slot), "duplicate alternate turn");
            }
            Check(admitted == limit && TryBeginSightSearch(0), "alternate search took primary budget");
        }
        foreach (int n in served) Check(n >= 3, "blocked actor starved");
        Time.frameCount += 5;
        Check(TryBeginAlternativeSearch(99) && alternativeWaiters.Count == 0, "stale requests blocked search");
        ResetSightTurns();
        Check(TryBeginAlternativeSearch(99), "new match inherited a request");
        Console.WriteLine("RIVAL_BLOCKED hz=" + fps + " scans=" + limit + " actors=100");
    }

    void TestPrimaryBudget()
    {
        ResetSightTurns();
        Time.smoothDeltaTime = .08f;
        AarisMobileStreamingFrameGate.LateFrameBusy = true;
        var seen = new int[RivalCount];
        for (int f = 0; f < RivalCount * 2; ++f)
        {
            Time.frameCount++;
            int scans = 0;
            for (int i = 0; i < RivalCount; ++i)
            {
                int slot = (i + f * 17) % RivalCount;
                if (!TryBeginSightSearch(slot)) continue;
                seen[slot]++;
                scans++;
                RecordPrimaryCost(.8f);
            }
            Check(scans == 1, "Expensive primary search admitted another actor");
            Check(TryBeginAlternativeSearch(f % RivalCount), "Primary spent the fallback budget");
        }
        foreach (int count in seen) Check(count == 2, "Crowded primary search starved a waiter");
        AarisMobileStreamingFrameGate.LateFrameBusy = false;
        Time.frameCount += 5;
        for (int slot = 0; slot < 8; ++slot)
        {
            Check(TryBeginSightSearch(slot), "Stale cost prevented outdoor recovery");
            RecordPrimaryCost(.06f);
        }
        Check(!TryBeginSightSearch(8), "Fast primary searches exceeded the count limit");
        Time.frameCount++;
        Check(TryBeginSightSearch(9), "Free turn denied");
        RecordPrimaryCost(8f);
        Check(TryBeginSightSearch(8) && !TryBeginSightSearch(10), "Lost a previously reserved turn");
        ResetSightTurns();
        Time.frameCount++;
        for (int i = 0; i < 8; ++i) Check(TryBeginSightSearch(i), "Cost leaked across matches");
        ResetSightTurns();
        Console.WriteLine("MEASURED_PRIMARY_PASS actors=100 busy=1 quiet=8 frames=200");
    }

    void TestMeasuredSearches()
    {
        ResetSightTurns();
        Time.smoothDeltaTime = .08f;
        Time.frameCount++;
        Check(TryBeginAlternativeSearch(0), "Fresh wave did not get an initial search");
        RecordAlternativeCost(.73f);
        for (int i = 1; i < RivalCount; ++i)
            Check(!TryBeginAlternativeSearch(i), "Spent frame accepted an extra sight search");
        var served = new int[RivalCount];
        for (int frame = 1; frame <= 200; frame++)
        {
            Time.frameCount++;
            int scans = 0, primary = 0;
            for (int i = 0; i < RivalCount; i++)
            {
                int slot = (frame * 31 + i) % RivalCount;
                if (TryBeginSightSearch(slot)) primary++;
                if (!TryBeginAlternativeSearch(slot)) continue;
                served[slot]++;
                scans++;
                RecordAlternativeCost(.73f);
            }
            Check(primary == 8 && scans == 1, "Expensive blocked checks interfered with a primary search");
        }
        foreach (int count in served) Check(count == 2, "Measured search cost stranded a waiter");

        // A gap on a quieter part of the map forgets the old indoor cost.
        Time.frameCount += 5;
        for (int i = 0; i < 3; i++)
        {
            Check(TryBeginAlternativeSearch(i), "Peak cost outlived the fight");
            RecordAlternativeCost(.12f);
        }
        Check(!TryBeginAlternativeSearch(3), "Excessive scans after cost recovery");
        AarisMobileStreamingFrameGate.LateFrameBusy = true;
        Time.frameCount++;
        Check(TryBeginAlternativeSearch(3), "Oldest reservation denied by streaming");
        RecordAlternativeCost(.34f);
        Check(!TryBeginAlternativeSearch(4), "Expensive fallback overlapped other native work");
        Time.frameCount++;
        Check(TryBeginAlternativeSearch(4), "Busy frame dropped queued sight turn");
        RecordAlternativeCost(.08f);
        Check(TryBeginAlternativeSearch(5) && !TryBeginAlternativeSearch(6),
            "Measured contention failed to bound the next reservation wave");
        AarisMobileStreamingFrameGate.LateFrameBusy = false;
        Time.frameCount++;
        Check(TryBeginAlternativeSearch(6) && TryBeginAlternativeSearch(7) && TryBeginAlternativeSearch(8),
            "Quiet frames could not restore full throughput");
        RecordAlternativeCost(12f);
        ResetSightTurns();
        Time.frameCount++;
        Check(TryBeginAlternativeSearch(0) && TryBeginAlternativeSearch(1) && TryBeginAlternativeSearch(2),
            "New match inherited a previous spike");
        ResetSightTurns();
        Console.WriteLine("MEASURED_SIGHT_PASS actors=100 primary=8 busy=1 quiet=3 frames=200");
    }

    // Supply a known blocking footprint. Use the production corner selection
    // and movement state. The island fixture also checks real collider hits.
    sealed class AarisOfflineBRDirector
    {
        internal int plans;
        /* PATROL_CORNERS */
        internal bool TryPatrolCorners(Vector3 feet, Vector3 goal, float hand,
            out Vector3 first, out Vector3 last)
        {
            plans++;
            return SelectPatrolCorners(feet, goal, hand, new Vector3(-6,0,-4),
                new Vector3(6,5,4), out first, out last);
        }
    }

    /* PATROL_PROGRESS */
    static void TestPatrolGuidance()
    {
        var director = new AarisOfflineBRDirector();
        var patrol = new PatrolProgress();
        var start = new Vector3(-10,0,0);
        var goal = new Vector3(10,0,0);
        var first = new Vector3(-6,0,-4);
        var last = new Vector3(6,0,-4);
        var desired = Vector3.zero;
        float left;
        patrol.Observe(goal, 20, 1);
        Check(patrol.Guide(director, start, 1, 1, false, 4, ref desired, out left) &&
            desired.z < 0 && Math.Abs(desired.magnitude - 4) < .001f && left > 5,
            "a new order waited for the next exploration search");
        patrol.Observe(goal, 17, 2);
        Check(patrol.Guide(director, first, 2, -1, true, 4, ref desired, out left) &&
            desired.x == 4 && desired.z == 0 && left == 12 && director.plans == 1,
            "lost the planned wall side or searched again at a corner");
        patrol.Observe(goal, 6, 3);
        Check(!patrol.Guide(director, last, 3, -1, false, 4, ref desired, out left),
            "did not return control after the last corner");
        patrol.Observe(start, 17, 4);
        Check(patrol.Guide(director, goal, 4, 1, false, 4, ref desired, out left) &&
            desired.z > 0, "new goal failed to reverse the approach");
        patrol.Observe(start, 17, 5.8f);
        Check(!patrol.Guide(director, goal, 5.8f, 1, true, 4, ref desired, out left),
            "stalled corner did not yield to local escape");
        patrol.Observe(start, 17, 6);
        Check(patrol.Guide(director, goal, 6, 1, true, 4, ref desired, out left), "retry failed");
        patrol.Observe(start, 17, 10);
        Check(!patrol.Guide(director, goal, 10, 1, false, 4, ref desired, out left) &&
            director.plans == 3, "long pause reused stale corners or forced unbudgeted work");
        patrol.Observe(start, 17, 11);
        Check(patrol.Guide(director, goal, 11, 1, true, 4, ref desired, out left), "retry after pause");
        patrol.Observe(Vector3.zero, 10, 12);
        Check(!patrol.Guide(director, goal, 12, 1, false, 4, ref desired, out left),
            "indoor destination inherited outdoor corners");
    }

    static void TestPatrolProgress()
    {
        var patrol = new PatrolProgress();
        var goal = new Vector3(30, 1, -2);
        for (int tick = 0; tick < 20; ++tick)
        {
            patrol.Observe(goal, 18f + (tick % 2), tick);
            Check(patrol.PreferExit == (tick >= 10), "Moving in a loop must trigger exit priority");
        }
        patrol.Observe(goal, 17f, 20f);
        Check(!patrol.PreferExit, "A metre of real progress should restore exploration");
        for (int tick = 21; tick <= 30; ++tick) patrol.Observe(goal, 17f, tick);
        Check(patrol.PreferExit, "Second stalled approach ignored");
        patrol.Observe(Vector3.zero, 50f, 31f);
        Check(!patrol.PreferExit, "An unrelated order inherited a detour");
        for (int tick = 32; tick <= 76; ++tick)
        {
            patrol.Observe(Vector3.zero, 81f - tick, tick);
            Check(!patrol.PreferExit, "Long advancing patrol was interrupted");
        }
        patrol.Observe(Vector3.zero, 50f, 92f);
        Check(!patrol.PreferExit, "An interrupted patrol counted time in combat");
    }

    static void TestMidMatchPressure()
    {
        AarisMobileStreamingFrameGate.constrained = false;
        AarisMobileStreamingFrameGate.temporary = false;
        Time.smoothDeltaTime = .1f;
        var crowd = new RivalPacingTests(true);
        for (int i = 0; i < RivalCount; i++)
            Check(crowd.TryBeginSightSearch(i) && crowd.TryBeginAlternativeSearch(i),
                "Healthy device lost its normal decision policy");
        AarisMobileStreamingFrameGate.temporary = true;
        turnMs = .6f;
        crowd.Step(.01f, 10);
        Check(turns == 2, "Unlisted device ignored expensive dormant work");
        crowd.Step(.17f, 10);
        Check(turns == 8, "Overdue actors lost their service floor on a warm phone");
        turnMs = 0;
        crowd.TestSightTurns(10, 8);
        crowd.TestBlockedSearches(10, 3);
        AarisMobileStreamingFrameGate.SeverePhysicsCatchup = true;
        crowd.TestBlockedSearches(10, 2);
        AarisMobileStreamingFrameGate.SeverePhysicsCatchup = false;
        crowd.ResetSightTurns();
        Time.frameCount++;
        for (int i = 0; i < 24; i++)
        {
            Check(crowd.TryBeginSightSearch(i) == (i < 8), "Primary wave escaped the limit");
            Check(crowd.TryBeginAlternativeSearch(i) == (i < 3), "Fallback wave escaped the limit");
        }
        AarisMobileStreamingFrameGate.temporary = false;
        for (int frame = 1; frame < 8; ++frame)
        {
            Time.frameCount++;
            for (int i = frame * 8; i < 24; i++)
                Check(crowd.TryBeginSightSearch(i) == (i < (frame + 1) * 8), "Primary release burst");
            for (int i = frame * 3; i < 24; i++)
                Check(crowd.TryBeginAlternativeSearch(i) == (i < (frame + 1) * 3), "Fallback release burst");
        }
        Time.frameCount++;
        for (int i = 0; i < RivalCount; i++)
            Check(crowd.TryBeginSightSearch(i) && crowd.TryBeginAlternativeSearch(i),
                "Recovered device retained a drained queue");
        Console.WriteLine("RIVAL_PRESSURE_PASS actors=24 primary=8 secondary=3 drain=7");
    }

    private static void TestExpensiveDormantTurns()
    {
        AarisMobileStreamingFrameGate.constrained = true;
        turnMs = 1.3f;
        var wave = new RivalPacingTests(true);
        wave.Step(.01f, 60);
        Check(turns == 1, "A single over-budget distant turn was followed by a second");
        wave.Step(.15f, 60);
        Check(turns == 2, "Late simulation burst exceeded the fast-frame catch-up slice");
        wave.Step(.19f, 30);
        Check(turns == 4, "Late simulation burst ignored the 5ms cap");
        turnMs = 9f;
        wave.Step(.2f, 30);
        Check(turns == 1, "One outlier admitted another over-budget turn");
        // After the transient, the untouched heap must serve every original
        // sleeper. The late actors keep their place even if already overdue.
        turnMs = 0f;
        for (int i = 1; i <= 20; ++i) wave.Step(.2f + i / 30f, 30);
        foreach (var actor in wave.rivals) Check(actor.count > 0, "Lost sleeping actor after catch-up");
        Console.WriteLine("DORMANT_COST_PASS actors=100 single=1 late60=2 late30=4 outlier=1");
    }

    private static void TestContendedDormantTurns()
    {
        AarisMobileStreamingFrameGate.constrained = true;
        AarisMobileStreamingFrameGate.LateFrameBusy = true;
        turnMs = .6f;
        var wave = new RivalPacingTests(true);
        int served = 0;
        for (int frame = 0; frame < 27; frame++)
        {
            wave.Step(.17f + frame / 30f, 30);
            Check(turns == 4, "Contended AI catch-up spiked or lost steady progress");
            served += turns;
        }
        foreach (var actor in wave.rivals) Check(actor.count > 0, "Continuous contention stranded a sleeper");
        wave.Step(1.1f, 60);
        Check(turns == 3, "Contention ignored the faster frame target");
        AarisMobileStreamingFrameGate.LateFrameBusy = false;
        wave.Step(1.14f, 30);
        Check(turns == 8, "A quiet frame did not immediately restore the full allowance");
        AarisMobileStreamingFrameGate.LateFrameBusy = true;
        wave.rivalSpatialPositions[99] = Vector3.zero;
        wave.WakeDormantRivalsNearPlayer(Vector3.zero, 1.18f);
        wave.Step(1.18f, 30);
        Check(firstSlot == 99, "Busy frame delayed a new close contact");
        AarisMobileStreamingFrameGate.LateFrameBusy = false;
        turnMs = 0f;
        Console.WriteLine("RIVAL_BUSY_FRAME_PASS turns=" + served + " actors=100 frames=27 peak30=4 peak60=3");
    }

    private static void TestSwipePressure()
    {
        AarisMobileStreamingFrameGate.constrained = true;
        AarisMobileStreamingFrameGate.IsInteractionFrame = true;
        var wave = new RivalPacingTests(true);
        turnMs = .61f;
        for (int i = 0; i < 50; i++)
        {
            wave.Step(.2f + i / 30f, 30);
            Check(turns == 2, "Gesture frame overran or starved distant turns");
        }
        foreach (var actor in wave.rivals) Check(actor.count > 0, "Gesture starved a distant actor");
        wave.TestBlockedSearches(10, 1);
        wave.TestSightTurns(30, 6);
        AarisMobileStreamingFrameGate.IsInteractionFrame = false;
        wave.Step(2f, 30);
        Check(turns == 8, "Camera release left reduced AI allowance");
        turnMs = 0f;
        Console.WriteLine("SWIPE_PRESSURE_PASS sleepers=100 frames=50 turnsPerFrame=2 fallback=1");
    }

    static RivalPacingTests CameraWave()
    {
        var wave = new RivalPacingTests(true);
        foreach (var actor in wave.rivals)
        {
            actor.nextFarSimulation = 10f;
            actor.probeAt = .1f;
            wave.ScheduleDormantRival(actor.slot, actor.NextDormantWakeTime);
        }
        return wave;
    }

    static void TestCameraProbeCost()
    {
        AarisMobileStreamingFrameGate.constrained = true;
        AarisMobileStreamingFrameGate.IsInteractionFrame = true;
        probeMs = .4f;
        var wave = CameraWave();
        wave.Step(.1f, 30);
        Check(turns == 0 && probes == 2, "swipe stacked " + probes + " visibility probes");
        int served = probes;
        for (int i = 1; i <= 50; i++)
        {
            wave.Step(.1f + i / 30f, 30);
            Check(probes <= 3 && turns == 0, "swipe catch-up overran probe allowance");
            served += probes;
        }
        Check(served == RivalCount, "camera sweep stranded a sleeper");
        AarisMobileStreamingFrameGate.IsInteractionFrame = false;
        CameraWave().Step(.1f, 30);
        Check(probes == 3, "quiet frame did not use normal probe allowance");
        probeMs = 1.3f;
        CameraWave().Step(.1f, 30);
        Check(probes == 1, "expensive first probe did not yield");
        wave = CameraWave();
        wave.rivalSpatialPositions[98] = wave.rivalSpatialPositions[99] = Vector3.zero;
        wave.WakeDormantRivalsNearPlayer(Vector3.zero, .1f);
        wave.Step(.1f, 30);
        Check(probes == 2 && float.IsPositiveInfinity(wave.rivals[98].probeAt) &&
            float.IsPositiveInfinity(wave.rivals[99].probeAt), "warp contacts lost priority");
        probeMs = 0;
        Console.WriteLine("CAMERA_PROBE_PASS actors=100 swipe=2 quiet=3 outlier=1 warp=2");
    }

    static void TestCrowdedArrival()
    {
        foreach (bool limited in new[] { true, false })
        {
            AarisMobileStreamingFrameGate.constrained = limited;
            var wave = CameraWave();
            // Six contacts enter together. Roster order is the reverse of range.
            for (int i = 0; i < 6; ++i)
                wave.rivalSpatialPositions[i] = new Vector3(75 - 14 * i, 0, 0);
            probeMs = 9f;
            wave.WakeDormantRivalsNearPlayer(Vector3.zero, .1f);
            wave.Step(.1f, 60);
            Console.WriteLine("RIVAL_ARRIVAL limited=" + limited + " probes=" + probes + " first=" + firstSlot);
            Check(probes == 1 && turns == 0, "Slow contact stacked more wakeups on its frame");
            Check(firstSlot == 5, "Roster order delayed the closest contact");
            wave.Step(.12f, 60);
            Check(probes == 1 && firstSlot == 4, "Remaining arrivals lost priority");

            // A second relocation can arrive before the first backlog drains.
            wave.rivalSpatialPositions[99] = new Vector3(1001, 0, 0);
            wave.WakeDormantRivalsNearPlayer(new Vector3(1000, 0, 0), .14f);
            wave.Step(.14f, 60);
            Check(firstSlot == 99 && probes == 1, "Obsolete contacts blocked the current location");
            probeMs = 0f;
            for (int i = 0; i < 8; i++) wave.Step(.16f + i / 60f, 60);
            foreach (var actor in wave.rivals)
                Check(float.IsPositiveInfinity(actor.probeAt) && actor.count == 0,
                    "Arrival lost a probe or advanced the independent combat clock");

            wave = CameraWave();
            wave.rivalSpatialPositions[99] = wave.rivalSpatialPositions[98] =
                wave.rivalSpatialPositions[97] = Vector3.zero;
            wave.WakeDormantRivalsNearPlayer(Vector3.zero, .1f);
            wave.Step(.1f, 60);
            Check(firstSlot == 97 && float.IsPositiveInfinity(wave.rivals[99].probeAt),
                "Cheap tied contacts failed to share a frame");
        }
        AarisMobileStreamingFrameGate.constrained = true;
    }

    void TestThreatSelection()
    {
        var random = new System.Random(68410);
        int oldTotal = 0, newTotal = 0;
        for (int test = 0; test < 4096; test++)
        {
            AarisOfflineRival one = null, two = null;
            float first = 86f * 86f, second = first;
            int original = 0;
            // Replay the previous strict roster-order rule. Integer ranges
            // deliberately give ties within a slice and across its boundary.
            for (int i = 0; i < RivalCount; i++)
            {
                var bot = rivals[i];
                int x = test == 0 ? (i < 12 ? 12 - i : 100) : random.Next(1, 106);
                bot.position = new Vector3(x, 0, 0);
                rivalSpatialPositions[i] = bot.position;
                rivalSpatialRegistered[i] = (i & 1) == 0;
                bot.IsAlive = test == 0 || random.Next(5) != 0;
                bot.HasVisibleBody = test == 0 || random.Next(4) != 0;
                bot.clear = test == 0 || test > 1 && random.Next(3) == 0;
                float distance = bot.position.sqrMagnitude;
                if (!bot.IsAlive || !bot.HasVisibleBody || distance >= second) continue;
                original++;
                if (!bot.clear) continue;
                if (distance < first)
                {
                    two = one; second = first;
                    one = bot; first = distance;
                }
                else { two = bot; second = distance; }
            }
            Time.time += 1f;
            threatChecks = 0;
            for (int frame = 0; frame < 9; frame++)
            {
                Time.frameCount++;
                int before = threatChecks;
                RefreshPlayerAttackers();
                int after = threatChecks;
                RefreshPlayerAttackers();
                Check(after - before <= 12 && after == threatChecks, "duplicate threat slice");
            }
            Check(attackerScanCursor == -1 && attackerOne == one && attackerTwo == two,
                "threat ranking changed");
            Check(threatChecks <= original, "extra sight tests");
            if (test == 0) Check(original == 12 && threatChecks == 2, "farthest-first crowd");
            oldTotal += original; newTotal += threatChecks;
        }
        Console.WriteLine("THREAT_SELECTION_PASS rosters=4096 checks=" + oldTotal + "->" + newTotal);
    }

    static void TestContactDecisions()
    {
        Vector3 forward = new Vector3(0, 0, 1);
        foreach (int hand in new[] { -1, 1 })
        {
            var search = new ContactSearch();
            search.Observe(default, forward * 8f, new Vector3(-.25f * hand, 0, 8), .1f);
            Check(search.RetreatSide(hand) == -hand, "Retreat ran into an approaching flank");
            Check(search.WatchExit(9.8f, .4f, forward, 5f, 3).x * hand > .25f,
                "Ignored a recent lateral sighting at the corner");
            Check(search.WatchExit(9.8f, 1.5f, forward, 5f, 3) == forward &&
                search.WatchExit(9.8f, .4f, forward, 20f, 3) == forward,
                "Predicted from stale or distant contact");
            Check(!search.AtContact(2.2f) && search.AtContact(2f), "early angle check");
            Check(search.Look(10, forward, -hand) == forward, "no arrival pause");
            Check(search.AtContact(2.3f) && !search.AtContact(3f), "lost the arrival margin");
            Check(search.CheckSide(10.15f, 0, false) == default &&
                search.CheckSide(10.35f, 1, true) == default, "no observation pause");
            search.Hear(forward * 8.3f, true, 10.38f);
            Check(search.Look(10.4f, forward, -hand).x * hand > 0, "missed observed exit");
            Check(search.CheckSide(10.4f, 0, false).x * hand > 0f, "stepped away from likely exit");
            float slow = search.CheckSide(10.65f, 3, true).magnitude;
            Check(slow > 0f && slow < search.CheckSide(10.65f, 3, false).magnitude,
                "cautious rival rushed search");
            Check(search.CheckSide(10.9f, 0, false) == default, "drift during second look");
            search.BlockStep();
            search.Hear(forward * 9.2f, true, 10.7f);
            Check(search.CheckSide(10.75f, 0, false) == default, "repeated a blocked step");
            Check(search.Look(11.3f, forward * -1f, -hand).x * hand < 0, "sweep drifted with turn");
            Check(search.CheckSide(11.36f, 0, false).x * hand < 0f, "No opposite peek at blocked doorway");
            search.BlockStep();
            Check(search.CheckSide(11.45f, 0, false) == default &&
                search.CheckSide(15.85f, 0, false) == default, "Repeated a blocked second peek");
            search.Hear(forward * 9.8f, true, 11.8f);
            Check(search.Look(12f, forward, -hand) == forward, "ignored moving footsteps");
            Check(search.CheckSide(12.6f, 3, false).x * hand < 0, "new clue kept blocked side");
            search.Hear(forward * 9.8f, false, 13f);
            Check(search.Look(13f, forward, hand) == forward, "expired contact reused the sweep");
            search.Observe(default, forward * 8f, new Vector3(-.25f * hand, 0, 8), 2f);
            search.Look(15, forward, -hand);
            Check(search.Look(15.4f, forward, -hand).x * hand < 0, "stale movement tracked");

            var stopped = new ContactSearch();
            stopped.Observe(default, forward * 8f, new Vector3(-.25f * hand, 0, 8), .1f);
            stopped.Observe(default, forward * 8f, forward * 8f, .12f);
            Check(stopped.RetreatSide(hand) == -hand, "A single short pause flipped the retreat lane");
            Check(stopped.WatchExit(16f, .1f, forward, 4f, 0).x * hand > 0f, "Blink reset approach");
            stopped.Observe(default, forward * 8f, forward * 8f, .18f);
            Check(stopped.RetreatSide(hand) == hand, "Retreat reused a stale lateral sighting");
            Check(stopped.WatchExit(16f, .1f, forward, 4f, 0) == forward, "Carried a stale running direction");
            stopped.Observe(default, forward * 8f, new Vector3(-1.8f * hand, 0, 8), .05f);
            Check(stopped.RetreatSide(hand) == hand, "Discontinuous movement steered the retreat");
            Check(stopped.WatchExit(16f, .1f, forward, 4f, 0) == forward, "Warp became a flanking cue");
            float priorSpeed = 0f;
            for (int i = 0; i <= 50; i++)
            {
                float d = 2f + .1f * i;
                float careful = ContactSearch.ApproachSpeed(4.2f, d, false, true);
                float normal = ContactSearch.ApproachSpeed(4.2f, d, false, false);
                float push = ContactSearch.ApproachSpeed(4.2f, d, true, false);
                Check(careful > 1.4f && careful >= priorSpeed && careful <= normal && normal <= push &&
                    push <= 4.2001f && (d < 6f || careful == 4.2f), "Search speed or range changed");
                priorSpeed = careful;
            }

            var stairs = new ContactSearch();
            stairs.Hear(forward * 3f, false, 15f);
            stairs.Look(15f, forward, hand);
            stairs.BlockStep();
            stairs.Hear(forward * 3f + Vector3.up * 2f, true, 15.45f);
            Check(stairs.Look(15.5f, forward, -hand).x * hand > 0 &&
                stairs.CheckSide(15.9f, 0, false) == default,
                "A change of floor restarted a blocked lateral step");

            var early = new ContactSearch();
            early.Hear(forward * 3f, false, 0f);
            early.Hear(forward * 3f + new Vector3(2f * hand, 0, 0), true, .4f);
            Check(early.WatchExit(.45f, 2f, forward, 6f, 1).x * hand > 0f &&
                early.WatchExit(2f, 2f, forward, 6f, 1) == forward, "Sound approach ignored age or travel");
            early.Look(.5f, forward, -hand);
            Check(early.CheckSide(.9f, 0, false).x * hand > 0, "Lost first sound at match time zero");

            // The first sound can be old even though the last two footsteps
            // form a fresh trail. Preserve the scan until the player leaves.
            var resume = new ContactSearch();
            Vector3 door = forward * 3f;
            Vector3 across = new Vector3(hand, 0f, 0f);
            resume.Hear(door, false, 16f);
            resume.Look(16f, forward, -hand);
            resume.BlockStep();
            resume.Hear(door + across * .15f, true, 17f);
            Check(resume.Look(17f, forward, -hand).x * hand > 0, "Nearby sound rewound the scan");
            resume.Hear(door + across * 2.25f, true, 17.34f);
            resume.Look(17.5f, forward, -hand);
            Check(resume.CheckSide(17.9f, 0, false).x * hand > 0,
                "Lost the fresh sprint after pausing at a doorway");

            var reversal = new ContactSearch();
            reversal.Hear(door, false, 18f);
            reversal.Hear(door - across * 1.4f, true, 18.35f);
            reversal.Hear(door + across * 1.6f, true, 18.5f);
            reversal.Look(18.6f, forward, -hand);
            Check(reversal.CheckSide(19f, 0, false).x * hand < 0,
                "An implausible reversal passed by measuring from the first sound");

            var linger = new ContactSearch();
            linger.Hear(door, false, 20f);
            linger.Hear(door + across * 2f, true, 20.35f);
            linger.Hear(door + across * 2.1f, true, 21.7f);
            linger.Look(22f, forward, -hand);
            Check(linger.CheckSide(22.4f, 0, false).x * hand < 0,
                "A new sound at rest prolonged an old crossing");

            foreach (string cue in new[] { "crossing", "teleport", "expired", "late", "vertical", "floorJump" })
            {
                var audio = new ContactSearch();
                audio.Hear(forward * 3, false, 20f);
                Vector3 delta = cue == "vertical" ? new Vector3(0, 2, 0) :
                    new Vector3(hand * (cue == "teleport" ? 7f : 2f), cue == "floorJump" ? 5f : 0f, 0);
                audio.Hear(forward * 3 + delta, true, cue == "expired" ? 21.8f : 20.4f);
                float arrival = cue == "late" || cue == "expired" ? 22f : 20.5f;
                audio.Look(arrival, forward, -hand);
                float movement = audio.CheckSide(arrival + .4f, 0, false).x * hand;
                Check(cue == "crossing" ? movement > 0 : movement < 0, "audio hint " + cue);
            }

            var step = new CombatStep();
            Check(step.AfterBurst(1f, .55f, 0, false) && step.Shifting(1.30f, true) &&
                !step.Shifting(1.36f, true), "Missing burst step or no braking margin");
            Check(!step.AfterBurst(2f, .8f, 0, false), "Balanced actor moved on every burst");
            Check(step.AfterBurst(3f, .9f, 0, false) && !step.Shifting(3.1f, false) &&
                !step.Shifting(3.2f, true), "Interrupted combat step resumed");
            Check(!step.AfterBurst(4f, .18f, 0, true), "Strafed between individual rounds");
            Check(step.Choose(10, 6, hand) == hand, "initial side");
            step.Blocked(10.1f);
            step.Blocked(10.1f);
            Check(!step.Pinned(10.2f), "Duplicate contacts stopped a legal reversal");
            Check(step.Choose(10.2f, 6, hand) == -hand, "continued into wall");
            step.Blocked(10.3f);
            Check(step.Pinned(10.4f) && !step.AfterBurst(10.4f, .85f, 0, true) &&
                !step.Pinned(10.8f), "Two blocked exits need a brief firing hold");
            Check(step.Choose(10.4f, 6, hand) == -hand, "reversed twice at corner");
            Check(step.Choose(12f, 6, hand) == hand, "side never released");
        }
        foreach (int hz in new[] { 10, 20, 30, 45, 60, 90, 120 })
        {
            // A repeated nearby sound may change the remembered point, but
            // cannot keep restarting the step or turn it into a circle.
            var scan = new ContactSearch();
            scan.Hear(forward * 5f, false, 0f);
            Vector3 total = default;
            for (int i = 0; i < 5 * hz; ++i)
            {
                float now = i / (float)hz;
                scan.Hear(forward * (5f + (i % 2) * .2f), true, now);
                scan.Look(now, forward, 1f);
                total += scan.CheckSide(now, 2, false) * (1f / hz);
            }
            Check(total.x >= .5f && total.x < .75f && total.z == 0f && total.y == 0f,
                "Repeated footsteps changed the size of the check at " + hz);
            Check(scan.Look(9f, forward * -1f, 1f) == forward &&
                scan.Look(9.45f, forward * -1f, 1f).x > 0f && scan.CheckSide(9.45f, 2, false) == default,
                "Long search froze on one side or repeated the step at " + hz);
        }
    }

    sealed class SightSweep
    {
        const float RivalShotHeight = 1.4f;
        internal sealed class Transform
        {
            internal Vector3 position = Vector3.zero, forward = new Vector3(0, 0, 1);
            internal Transform parent;
            internal bool IsChildOf(Transform root) => this == root || parent == root;
        }
        sealed class Collider { internal Transform transform; }
        struct Ray { internal Ray(Vector3 origin, Vector3 direction) { } }
        struct RaycastHit { internal Collider collider; }
        enum QueryTriggerInteraction { Ignore }
        static class Physics
        {
            internal const int DefaultRaycastLayers = -5;
            internal static int calls, count;
            internal static Collider contact;
            internal static int RaycastNonAlloc(Ray ray, RaycastHit[] hits, float length, int layers,
                QueryTriggerInteraction triggers)
            {
                Check(length == .48f && layers == DefaultRaycastLayers, "changed muzzle segment");
                calls++;
                int used = Math.Min(hits.Length, count);
                for (int i = 0; i < used; i++) hits[i].collider = contact;
                return used;
            }
        }
        readonly Transform transform = new Transform();
        readonly RaycastHit[] sightHits = new RaycastHit[20], crowdedSightHits = new RaycastHit[128];
        SightSweep owner => this;
        bool streamedWall;
        int longRays;
        Transform visible;
        void EnsurePhysicalCombatBuffers() { }
        bool HasInactiveRivalShotCover(Ray ray, float length) => streamedWall;
        bool TryGetSightHit(Transform victim, out RaycastHit hit)
        {
            longRays++;
            hit = default;
            return victim == visible;
        }
        /* ALTERNATE_SIGHT */
        /* MUZZLE */

        internal void Test()
        {
            var near = new Transform();
            visible = new Transform();
            bool open = false;
            Physics.calls = Physics.count = 0;
            for (int i = 0; i < 6; i++)
                Check(HasAlternativeSight(i == 5 ? visible : near, ref open) == (i == 5), "long ray was shared");
            Check(Physics.calls == 1 && longRays == 6, "expected one short and six distinct long rays");
            streamedWall = true;
            Check(!MuzzlePathClear(visible) && !HasSightToRival(visible), "reused clearance for a shot or next scan");
            streamedWall = false;
            Physics.contact = new Collider { transform = new Transform { parent = near } };
            Physics.count = 1;
            open = false;
            Check(!HasAlternativeSight(near, ref open) && !open, "victim contact counted as clear for all");
            Check(!HasAlternativeSight(visible, ref open) && !open, "fired through a different rival");
            Check(MuzzlePathClear(near) && !MuzzlePathClear(visible), "wrong target exception");
            Physics.contact.transform.parent = transform;
            Physics.count = 24;
            Physics.calls = 0;
            Check(HasAlternativeSight(visible, ref open) && open && Physics.calls == 2,
                "self-only overflow must use the larger buffer and remain clear");
            Physics.count = 128;
            Check(!HasSightToRival(visible) && !MuzzlePathClear(visible), "saturated buffer allowed an unsafe hit");
            Console.WriteLine("RIVAL_ALTERNATE_SIGHT_PASS candidates=6 emptyMuzzleRays=1 longRays=6");
        }
    }

    internal static void Run()
    {
        var wave = new RivalPacingTests(false);
        for (int frame = 0; frame < 7; frame++)
        {
            Check(wave.TryBeginDetailedRig(frame), "lost the next frame's rig slot");
            for (int remaining = 6 - frame; remaining > 0; remaining--)
                Check(!wave.TryBeginDetailedRig(frame), "stacked rival rigs during a camera turn");
        }
        Check(new RivalPacingTests(false).TryBeginDetailedRig(6), "rig admission leaked across matches");
        Console.WriteLine("RIVAL_RIG_WAVE_PASS rivals=7 frames=7");
        new SightSweep().Test();
        new RivalPacingTests(false).TestThreatSelection();
        TestContactDecisions();
        TestMidMatchPressure();
        TestExpensiveDormantTurns();
        TestContendedDormantTurns();
        TestSwipePressure();
        TestCameraProbeCost();
        TestCrowdedArrival();
        new RivalPacingTests(true).TestMeasuredSearches();
        new RivalPacingTests(true).TestPrimaryBudget();
        TestPatrolProgress();
        TestPatrolGuidance();
        foreach (bool constrained in new[] { false, true })
        {
            AarisMobileStreamingFrameGate.constrained = constrained;
            Replay(60, 7); Replay(30, 12); Replay(15, 22); Replay(10, 31);
        }
        var r = new RivalPacingTests(true);
        r.TestSightTurns(60, 4);
        r.TestSightTurns(30, 6);
        r.TestSightTurns(10, 8);
        r.TestBlockedSearches(60, 1);
        r.TestBlockedSearches(30, 2);
        AarisMobileStreamingFrameGate.SeverePhysicsCatchup = true;
        r.TestSightTurns(10, 8);
        r.TestBlockedSearches(60, 1);
        r.TestBlockedSearches(15, 2);
        r.TestBlockedSearches(12, 2);
        r.TestBlockedSearches(10, 2);
        AarisMobileStreamingFrameGate.SeverePhysicsCatchup = false;
        r.TestBlockedSearches(10, 3);
        turnMs = .6f;
        r.Step(.01f, 30);
        Check(turns == 2, "expensive turn burst");
        r.Step(.16f, 30);
        Check(turns == 8, "overdue service floor");
        turnMs = 0;
        r.rivalSpatialPositions[99] = Vector3.zero;
        r.WakeDormantRivalsNearPlayer(Vector3.zero, .2f);
        Check(r.dormantRivalWakeTimes[50] == 0, "warp delayed an overdue turn");
        r.Step(.2f, 30);
        Check(firstSlot == 99, "new close rival behind backlog");
        r = new RivalPacingTests(false);
        r.WakeDormantRivalsNearPlayer(Vector3.zero, .001f);
        r.Step(.001f, 60);
        Check(turns == 1 && probes == 31, "probes spent full turn allowance");
        r.TestPatrol();
        Console.WriteLine("RIVAL_PACING_PASS");
    }
}
#endif
