// Controlled handoff and terrain APIs only. The runner injects the production
// director methods and compiles the real AarisRivalFlight struct unchanged.
using System;
using System.IO;
using UnityEngine;

namespace UnityEngine
{
    struct Vector3
    {
        internal float x, y, z;
        internal Vector3(float x, float y, float z) { this.x=x; this.y=y; this.z=z; }
        internal static readonly Vector3 one = new Vector3(1,1,1);
        internal static readonly Vector3 up = new Vector3(0,1,0), down = new Vector3(0,-1,0);
        internal float sqrMagnitude => x*x+y*y+z*z;
        internal float magnitude => (float)Math.Sqrt(sqrMagnitude);
        internal Vector3 normalized => this * (1f/magnitude);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);
        public static Vector3 operator *(Vector3 a, float f) => new Vector3(a.x*f,a.y*f,a.z*f);
        internal static Vector3 Cross(Vector3 a, Vector3 b) => new Vector3(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);
        internal static Vector3 Lerp(Vector3 a, Vector3 b, float f) => a+(b-a)*Mathf.Clamp01(f);
    }
    struct Quaternion
    {
        internal static Quaternion identity;
        internal static int eulers;
        internal float pitch, yaw;
        internal static Quaternion Euler(float x, float y, float z)
        {
            eulers++;
            return new Quaternion { pitch=x, yaw=y };
        }
        public static Quaternion operator *(Quaternion a, Quaternion b) =>
            new Quaternion { pitch=a.pitch+b.pitch, yaw=a.yaw+b.yaw };
        internal static Quaternion LookRotation(Vector3 d) { if (!(d.sqrMagnitude>0)) throw new Exception("heading"); return identity; }
    }
    // Record the inputs to native matrix construction. No renderer is simulated.
    struct Matrix4x4
    {
        internal static int builds;
        internal float m03, m13, m23, scale, pitch, yaw;
        internal static Matrix4x4 TRS(Vector3 p, Quaternion q, Vector3 s)
        {
            builds++;
            return new Matrix4x4 { m03=p.x, m13=p.y, m23=p.z, scale=s.x, pitch=q.pitch, yaw=q.yaw };
        }
    }
    class Camera
    {
        internal Camera transform => this;
        internal Vector3 position => default;
    }
    struct Plane
    {
        internal Vector3 normal;
        internal float distance;
        internal float GetDistanceToPoint(Vector3 point) => point.z + distance;
    }
    static class GeometryUtility
    {
        internal static void CalculateFrustumPlanes(Camera camera, Plane[] planes)
        {
            for (int i=0; i<planes.Length; i++) planes[i] = new Plane { normal = new Vector3(0,0,1) };
        }
    }
    static class Mathf
    {
        internal const float PI = (float)Math.PI;
        internal static float Cos(float n) => (float)Math.Cos(n);
        internal static float Sin(float n) => (float)Math.Sin(n);
        internal static float Max(float a,float b) => Math.Max(a,b);
        internal static float Min(float a,float b) => Math.Min(a,b);
        internal static float Abs(float a) => Math.Abs(a);
        internal static float Clamp01(float a) => Max(0,Min(1,a));
        internal static float Lerp(float a,float b,float f) => a+(b-a)*Clamp01(f);
    }
}

namespace Aaris.MapReview
{
    class Fixture
    {
        static class AarisMobileStreamingFrameGate
        {
            internal static bool PaceOptionalWork, IsInteractionFrame;
        }
        const int RivalCount = 100;
        readonly AarisRivalFlight[] flights = new AarisRivalFlight[RivalCount];
        readonly float[] nextLandingProbe = new float[RivalCount];
        readonly bool[] populatedSlots = new bool[RivalCount], finalApproachChecked = new bool[RivalCount];
        readonly object[] rivals = new object[RivalCount], spawnHits = new object[24];
        readonly AarisOfflineHealth playerHealth = new AarisOfflineHealth();
        readonly object player = new object();
        readonly Random random;
        readonly Fixture matchEnd, nearbyColliders;
        int plannedFlights, siteAttempts, landingSlot = -1, spawnedRivals, activeRivals, playerEliminations;
        float transportClock;
        bool blocked, failed;
        int glideReads, renderStep;
        static int views, visible, priorMatrices, matrixCalls, pitchCalls;
        readonly Camera view = new Camera();
        static int slicedFrames, peakThirtyHz;
        Vector3? occupied;
        static readonly float[][] terrain = new float[4][];
        Fixture(int seed) { random = new Random(seed); matchEnd = nearbyColliders = this; }

        readonly Plane[] flightFrustum = new Plane[6];
        readonly Matrix4x4[] airborneBodies = new Matrix4x4[RivalCount], airborneWings = new Matrix4x4[RivalCount];

        /* PRODUCTION */

        void CheckPoses()
        {
            var camera = view;
            plannedFlights = RivalCount;
            for (int i=0; i<RivalCount; i++)
            {
                flights[i] = new AarisRivalFlight {
                    exit = new Vector3(i,120,100), destination = new Vector3(i,0,100),
                    heading = new Quaternion { yaw=i }, exitAt=1, openAt=3, landAt=10
                };
            }
            foreach (float clock in new[] { .5f, 1f, 3f, 3.3f, 4f, 10f })
            {
                transportClock = clock;
                Quaternion.eulers = Matrix4x4.builds = 0;
                CollectFlightPoses(camera, out int people, out int wings);
                float open = Mathf.Clamp01((clock-3f)/.6f);
                Check(people == (clock<1 ? 0 : 100), "exit clock");
                Check(wings == (clock>3 && clock<10 ? 100 : 0), "canopy lifetime");
                for (int i=0; i<people; i++)
                {
                    var feet = flights[i].Position(clock);
                    var body = airborneBodies[i];
                    Check(body.pitch == 72f*(1-open) && body.yaw == i && body.scale == 1 &&
                        body.m03 == feet.x && body.m13 == feet.y && body.m23 == feet.z, "body pose");
                    if (i>=wings) continue;
                    var wing = airborneWings[i];
                    Check(wing.pitch == 0 && wing.yaw == i && wing.scale == open &&
                        wing.m03 == feet.x && wing.m13 == feet.y+1.3f && wing.m23 == feet.z, "wing pose");
                }
                int expected = people + (open<1 ? wings : 0);
                Check(Matrix4x4.builds == expected, "TRS calls " + Matrix4x4.builds + " expected " + expected);
                Check(Quaternion.eulers <= (open==0 ? 1 : open==1 ? 0 : people),
                    "redundant Euler calls " + Quaternion.eulers);
            }
            // Culling and diversion leave different indices in the two output arrays.
            transportClock = 2;
            populatedSlots[0] = true;
            flights[2].exit.z = flights[2].destination.z = -100;
            flights[3].openAt = flights[3].exitAt;
            CollectFlightPoses(camera, out int mixed, out int deployed);
            Check(mixed == 98 && deployed == 1 && airborneBodies[1].yaw == 3 &&
                airborneWings[0].yaw == 3, "compacted mixed poses");
        }

        class AarisOfflineHealth { internal bool IsDead; }
        class AarisOfflineRival { internal void Initialize(params object[] args) { } }
        class GameObject
        {
            internal GameObject(string name) { }
            internal GameObject transform => this;
            internal void SetPositionAndRotation(Vector3 point, Quaternion rotation) { }
            internal T AddComponent<T>() where T : new() => new T();
        }
        enum QueryTriggerInteraction { Ignore }
        static class Physics
        {
            internal const int DefaultRaycastLayers = -5;
            internal static int OverlapBoxNonAlloc(params object[] args) => 0;
        }
        static class AarisPhysicsHitBuffer { internal static bool ContainsNonTerrain(object[] hits, int count) => false; }
        void TrackRivalPosition(int slot, AarisOfflineRival bot, Vector3 p) =>
            Check((p-flights[slot].destination).sqrMagnitude < .00001f, "handoff moved");
        void FailMatchSetup() { failed = true; }
        bool IsRivalSpaceClear(Vector3 p, int i, float d) => true;
        bool SpawnClear(Vector3 p) => !occupied.HasValue || (occupied.Value-p).sqrMagnitude > .1f;
        bool HasPotentialInactiveObstacle(Vector3 p, Vector3 h, Quaternion q) =>
            blocked || ((int)Math.Abs(p.x+2*p.z)) % 7 == 0;

        bool TryGetGround(float x, float z, out float height) => TrySampleIsland(x,z,out height,2,true);
        bool TrySampleIsland(float x, float z, out float height, float margin, bool walkable)
        {
            if (!walkable) glideReads++;
            height = 0;
            if (Math.Abs(x) > 1000-margin || Math.Abs(z) > 1000-margin ||
                Math.Abs(x) < margin || Math.Abs(z) < margin) return false;
            float[] map = terrain[(x<0?0:2)+(z<0?0:1)];
            if (map == null) return true;
            int u = (int)Math.Round((x<0?x+1000:x)*2.048f);
            int v = (int)Math.Round((z<0?z+1000:z)*2.048f);
            int index = v*2049+u;
            height = map[index];
            if (!walkable) return true;
            float dx = (map[index+1]-map[index-1])*1.024f;
            float dz = (map[index+2049]-map[index-2049])*1.024f;
            return height > -37.35f && 1/Math.Sqrt(1+dx*dx+dz*dz) >= .78;
        }

        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        void Run(int seed, float dt)
        {
            float angle = seed * 2.399963f;
            var d = new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*920;
            var start = Vector3.up*510-d;
            var end = Vector3.up*510+d;
            float duration = 1840f/76;
            bool diverted = false;
            int lastPlanned = 0;
            int completedSamples = 0;
            for (float clock = 0; clock < 95 && spawnedRivals < RivalCount; clock += dt)
            {
                bool ahead = lastPlanned > 0 && flights[lastPlanned - 1].exitAt - clock >= 2f;
                int beforeSample = nextGlideSample;
                glideReads = 0;
                bool due = AdvanceFlights(start,end,duration,clock);
                // Count only production terrain queries. The independent
                // path replay below also calls the same native API fixture.
                completedSamples += glideReads;
                if (AarisMobileStreamingFrameGate.PaceOptionalWork && dt <= 1f/30)
                {
                    peakThirtyHz = Math.Max(peakThirtyHz, glideReads);
                    Check(glideReads <= 5, "stacked glide probes despite available lead");
                    if (nextGlideSample != 0)
                    {
                        slicedFrames++;
                        Check(nextGlideSample < 20 && plannedFlights == lastPlanned,
                            "partial seat published");
                        Check(!populatedSlots[plannedFlights], "partial flight spawned a bot");
                    }
                    if (beforeSample > 0 && plannedFlights > lastPlanned)
                        Check(beforeSample + glideReads >= 20, "skipped resumed glide checks");
                }
                if (ahead && AarisMobileStreamingFrameGate.IsInteractionFrame)
                {
                    Check(plannedFlights == lastPlanned, "unnecessary planning on swipe");
                    Check(glideReads == 0 && nextGlideSample == beforeSample,
                        "swipe discarded or advanced a deferred glide");
                }
                Check(!failed, "no site found");
                Check(plannedFlights-lastPlanned <= 4, "planning burst");
                if (lastPlanned == 0 || flights[lastPlanned-1].exitAt >= clock + 2f)
                    Check(plannedFlights-lastPlanned <= 1, "stacked height checks ahead of departure");
                for (int i = lastPlanned; i < plannedFlights; i++)
                {
                    var f = flights[i];
                    Check(f.exitAt >= clock && f.exitAt < duration*.95f, "missed exit " + seed + " seat " + i);
                    Check((f.exit-Vector3.Lerp(start,end,f.exitAt/duration)-Vector3.down*7).magnitude < .001f, "off aircraft");
                    Check(f.exitAt < f.openAt && f.openAt < f.landAt, "missing canopy");
                    Check((f.Position(f.landAt)-f.destination).magnitude < .001f, "missed landing");
                    Check(i == 0 || f.exitAt > flights[i-1].exitAt, "unstaggered exits");
                    for (int j = 0; j < i; j++)
                        Check(HorizontalDistanceSquared(f.destination,flights[j].destination) >= 38*38, "duplicate pad");
                    float lastY=f.exit.y;
                    for (float time=f.exitAt; time<=f.landAt; time+=.1f)
                    {
                        var p=f.Position(time);
                        Check(TrySampleIsland(p.x,p.z,out float surface,0,false) && surface<=p.y+.25f,
                              "glide intersects terrain at seat " + i);
                        Check(p.y<=lastY+.001f && p.y>=f.destination.y-.001f, "discontinuous altitude");
                        lastY=p.y;
                    }
                    TrySpawnSlot(i);
                    Check(!populatedSlots[i], "combat in flight");
                }
                // Sample staggered real flight phases as well as the 100-person
                // stress case. Counts are for this fixture's synthetic view.
                if ((renderStep++ & 15) == 0)
                {
                    Matrix4x4.builds = Quaternion.eulers = 0;
                    CollectFlightPoses(view, out int people, out int wings);
                    Check(Matrix4x4.builds >= people && Matrix4x4.builds <= people+wings &&
                        Quaternion.eulers <= people, "unexpected pose work");
                    views++;
                    visible += people;
                    priorMatrices += people + wings;
                    matrixCalls += Matrix4x4.builds;
                    pitchCalls += Quaternion.eulers;
                }
                lastPlanned = plannedFlights;
                if (due)
                {
                    int before = spawnedRivals;
                    var f = flights[landingSlot];
                    Check(clock >= f.landAt, "early admission");
                    if (!diverted && terrain[0] == null)
                    {
                        occupied = f.destination;
                        TrySpawnSlot(landingSlot);
                        Check(spawnedRivals == before, "occupied landing");
                        diverted = flights[landingSlot].landAt > clock;
                        if (diverted)
                            Check((flights[landingSlot].Position(clock)-f.Position(clock)).magnitude < .001f, "diversion warped");
                        continue;
                    }
                    TrySpawnSlot(landingSlot);
                    TrySpawnSlot(landingSlot);
                    Check(spawnedRivals == before+1, "double landing");
                }
                Check(LivingContestants == 101 && !playerHealth.IsDead, "passenger lost");
                Check(AllowRivalDuel == (spawnedRivals>=2), "duel gating");
            }
            Check(spawnedRivals == 100 && (terrain[0]!=null || diverted), "incomplete manifest");
            Check(completedSamples >= 100*20 && nextGlideSample == 0, "incomplete safety sampling");
            activeRivals--;
            Check(LivingContestants == 100 && LocalKills == 0, "bot credit");
            activeRivals--; playerEliminations++;
            Check(LivingContestants == 99 && LocalKills == 1, "player credit");
            playerHealth.IsDead = true;
            Check(CurrentPlacement == 99 && LivingContestants == 98, "defeat placement");
        }
        static void Jump(int fps, bool held)
        {
            float dt = 1f/fps, speed=(float)Math.Sqrt(2*21.5*.9), remaining=.09f, y=0, top=0;
            for(int i=0;i<fps;i++)
            {
                float v = speed;
                speed -= dt*21.5f;
                float mean = (v+speed)*.5f;
                if(!held && v>0) mean+=ShortJumpCorrection(v,21.5f,1.65f,remaining,dt,ref speed);
                remaining=Math.Max(0,remaining-dt);
                y+=mean*dt; top=Math.Max(top,y);
            }
            Check(Math.Abs(top-(held?.9f:.732f)) < .035f && y<0, "jump " + fps + ": " + top);
        }
        public static void Main(string[] args)
        {
            new Fixture(0).CheckPoses();
            if (args.Length>0)
                for (int i=0;i<4;i++)
                {
                    byte[] bytes=File.ReadAllBytes("terrain"+(i/2+1)+(i%2+1)+".dat");
                    terrain[i]=new float[2049*2049];
                    Buffer.BlockCopy(bytes,0,terrain[i],0,bytes.Length);
                }
            for (int i=0;i<120;i++) new Fixture(i).Run(i,1f/(i%2==0?10:60));
            AarisMobileStreamingFrameGate.PaceOptionalWork = AarisMobileStreamingFrameGate.IsInteractionFrame = true;
            for (int i=0;i<120;i++) new Fixture(i).Run(i,1f/(i%2==0?10:60));
            AarisMobileStreamingFrameGate.IsInteractionFrame = false;
            for (int i=0;i<24;i++) new Fixture(i).Run(i,1f/30);
            Check(matrixCalls < priorMatrices && pitchCalls < visible, "no steady flight reuse");
            Console.WriteLine("SYNTHETIC_VIEW samples=" + views + " bodies=" + visible +
                " Euler=" + pitchCalls + " previous_TRS=" + priorMatrices + " TRS=" + matrixCalls);
            Check(slicedFrames > 10000 && peakThirtyHz == 5, "glide slicing was not exercised");
            Console.WriteLine("PACED_FLIGHTS extra_seats=2400 partial_frames=" + slicedFrames +
                " peak_glide_reads_at_30_or_60=" + peakThirtyHz);
            AarisMobileStreamingFrameGate.PaceOptionalWork = AarisMobileStreamingFrameGate.IsInteractionFrame = false;
            var impossible = new Fixture(0) { blocked=true };
            for(int i=0;i<24;i++) impossible.AdvanceFlights(Vector3.up*500, new Vector3(900,500,0),24,i*.1f);
            Check(impossible.failed && impossible.spawnedRivals==0, "empty match victory");
            foreach(int fps in new[] {10,15,20,30,60,90,120}) { Jump(fps,true); Jump(fps,false); }
            Console.WriteLine("PASS 120 routes twice (normal and swipe), 24000 seats, blocked pads, score and 14 jump cases. Terrain: " +
                (args.Length>0 ? "saved height fields" : "flat fixture"));
        }
    }
}
