using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    public sealed partial class AarisOfflineBRDirector
    {
        private readonly AarisRivalFlight[] flights = new AarisRivalFlight[RivalCount];
        private readonly bool[] finalApproachChecked = new bool[RivalCount];
        private readonly float[] nextLandingProbe = new float[RivalCount];
        private readonly Matrix4x4[] airborneBodies = new Matrix4x4[RivalCount];
        private readonly Matrix4x4[] airborneWings = new Matrix4x4[RivalCount];
        private readonly Plane[] flightFrustum = new Plane[6];
        private int plannedFlights, siteAttempts, landingSlot = -1;
        private float transportClock;
        private Mesh wingMesh;
        private Material flightPaint;

        // A passenger is alive before ejection and throughout freefall. A
        // successful handoff changes neither placement nor the remaining count.
        internal const int ContestantCapacity = RivalCount + 1;
        internal int LivingContestants => RivalCount - spawnedRivals + activeRivals +
            (playerHealth != null && !playerHealth.IsDead ? 1 : 0);
        internal int LocalKills => playerEliminations;
        private const float ArrivalLookahead = 7f;
        private float firstTouchdown = float.PositiveInfinity;
        private const int GlideSamples = 20;
        private AarisRivalFlight pendingFlight;
        private int nextGlideSample;

        // Share native terrain reads across frames while the next passenger
        // still has time. Never publish a partial route or reroll its pad.
        // A stall consumes the lead, so the next call can finish it at once.
        private static int GlideSampleBudget(float lead, float frameSeconds)
        {
            if (lead < .8f || frameSeconds >= .15f) return 4 * GlideSamples;
            if (frameSeconds <= .045f) return 5;
            if (frameSeconds <= .085f || lead >= 1.5f) return 10;
            return GlideSamples;
        }

        private bool AdvanceFlights(Vector3 start, Vector3 end, float duration, float clock)
        {
            float elapsed = clock - transportClock;
            transportClock = clock;
            // Even at 10 Hz the normal route has > 200 frames. Bound terrain
            // and overlap work independently of the number already in flight.
            // One accepted pad can require 20 height queries plus overlaps.
            // Spread those checks across the route instead of spending four
            // full plans on the first flight frame. Retain the retry budget
            // if the next exit is close or the first pad is obstructed.
            float lead = plannedFlights == 0 ? 0f : flights[plannedFlights - 1].exitAt - clock;
            int budget = 4;
            if (lead >= 6f) budget = 0;
            else if (lead >= 2f) budget = 1;
            // A full pad test includes 20 height samples. On a gesture,
            // consume the lead we already have instead of sampling distant
            // exits. Keep the original four retries near a deadline.
            bool protectingInput = AarisMobileStreamingFrameGate.PaceOptionalWork &&
                AarisMobileStreamingFrameGate.IsInteractionFrame;
            if (protectingInput && lead >= 1.25f) budget = lead >= 2f ? 0 : 1;
            float safety = plannedFlights == 0 ? .04f * duration - clock : lead;
            int samples = AarisMobileStreamingFrameGate.PaceOptionalWork ?
                GlideSampleBudget(safety, elapsed) : 4 * GlideSamples;
            while (plannedFlights < RivalCount && budget-- > 0 && samples > 0)
            {
                if (TryPlanFlight(plannedFlights, start, end, duration, ref samples, out var plan))
                {
                    flights[plannedFlights++] = plan;
                    if (plan.landAt < firstTouchdown) firstTouchdown = plan.landAt;
                    siteAttempts = 0;
                    if (flights[plannedFlights - 1].exitAt > clock + .5f) break;
                }
                else if (nextGlideSample != 0) break;
                else if (++siteAttempts >= 96)
                {
                    // Never silently drop a passenger or award a short match.
                    matchEnd.FailMatchSetup();
                    return false;
                }
            }

            // Planning can still add an earlier arrival above. Until even the
            // earliest seat needs a query body, skip the whole passenger scan.
            if (clock + ArrivalLookahead < firstTouchdown) return false;

            // Flight lengths vary. Select the earliest actual touchdown, not
            // the next seat number. A denied native slot stays pending.
            float earliest = float.PositiveInfinity;
            int approach = -1;
            float firstApproach = clock + 1.6f;
#if UNITY_ANDROID && !UNITY_EDITOR
            int prepare = -1;
            float prepareBy = clock + ArrivalLookahead;
#endif
            for (int i = 0; i < plannedFlights; i++)
            {
                if (populatedSlots[i] || clock < nextLandingProbe[i]) continue;
                float at = flights[i].landAt;
                if (at <= clock && at < earliest)
                {
                    landingSlot = i;
                    earliest = at;
                }
                else if (at > clock && at < firstApproach && !finalApproachChecked[i])
                {
                    firstApproach = at;
                    approach = i;
                }
#if UNITY_ANDROID && !UNITY_EDITOR
                if (at > clock && at < prepareBy && rivalHeadQueries[i] == null)
                {
                    prepare = i;
                    prepareBy = at;
                }
#endif
            }
            if (approach >= 0 && (!protectingInput || firstApproach - clock <= .65f))
                finalApproachChecked[approach] = CheckLanding(approach);
            if (earliest <= clock) return true;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Use a spare, admitted frame ahead of the earliest arrival.
            // Never race the initial pool, defer a due seat or activate an
            // actor before touchdown. CanAttemptRivalSpawn still retries.
            if (prepare >= 0 && approach < 0 && rivalVisualPrewarmComplete &&
                AarisMobileStreamingFrameGate.IsConstrainedDevice())
                PrepareRivalQuery(prepare);
#endif
            landingSlot = -1;
            return false;
        }

        private bool TryPlanFlight(int slot, Vector3 start, Vector3 end, float duration,
            ref int samples, out AarisRivalFlight result)
        {
            if (nextGlideSample == 0 && !TryChooseFlight(slot, start, end, duration, out pendingFlight))
            {
                result = default;
                return false;
            }
            result = pendingFlight;
            // Stop before the first untested sample. A blocked ridge counts as
            // one rejected site regardless of the number of preceding slices.
            while (nextGlideSample < GlideSamples && samples > 0)
            {
                samples--;
                Vector3 p = result.Position(Mathf.Lerp(result.openAt, result.landAt,
                    .9f * nextGlideSample / GlideSamples));
                if (!TrySampleIsland(p.x, p.z, out float y, 0f, false) || y > p.y - 10f)
                {
                    nextGlideSample = 0;
                    return false;
                }
                nextGlideSample++;
            }
            if (nextGlideSample < GlideSamples) return false;
            nextGlideSample = 0;
            return true;
        }

        private bool TryChooseFlight(int slot, Vector3 start, Vector3 end, float duration,
            out AarisRivalFlight result)
        {
            result = default;
            float fraction = AarisRivalFlight.ExitFraction(slot, RivalCount, (float)random.NextDouble());
            Vector3 along = (end - start).normalized;
            Vector3 across = Vector3.Cross(Vector3.up, along);
            Vector3 origin = Vector3.Lerp(start, end, fraction);
            // Stratify both sides of the route. Some fighters take short
            // dives near the path, others open early for the outer districts.
            float lane = (slot * 7 + siteAttempts * 5) % 13;
            float drift = (lane - 6f + (float)random.NextDouble() - .5f) * 108f;
            float forward = (float)random.NextDouble() * 470f - 150f;
            if (slot < RivalCount / 5) forward += 155f;
            if (slot >= RivalCount * 4 / 5) forward -= 260f;
            Vector3 site = origin + along * forward + across * drift;
            if (!TryLandingPad(site, slot, 38f, out Vector3 pad)) return false;
            result = AarisRivalFlight.Plan(start, end, duration, fraction, pad, (float)random.NextDouble());
            return true;
        }

        private bool TryLandingPad(Vector3 site, int slot, float spacing, out Vector3 pad)
        {
            pad = default;
            if (Mathf.Abs(site.x) > 950f || Mathf.Abs(site.z) > 950f ||
                !TryGetGround(site.x, site.z, out float ground)) return false;
            pad = new Vector3(site.x, ground + .08f, site.z);
            for (int i = 0; i < plannedFlights; i++)
                if (i != slot && HorizontalDistanceSquared(pad, flights[i].destination) < spacing * spacing)
                    return false;
            // Use the same loaded + streamed obstacle checks as ground AI.
            // Check above head height as well, to reject landings under roofs.
            Vector3 middle = pad + Vector3.up * 16f;
            Vector3 half = new Vector3(.65f, 15.7f, .65f);
            if (nearbyColliders != null &&
                nearbyColliders.HasPotentialInactiveObstacle(middle, half, Quaternion.identity)) return false;
            int count = Physics.OverlapBoxNonAlloc(middle, half, spawnHits, Quaternion.identity,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            return count < spawnHits.Length && !AarisPhysicsHitBuffer.ContainsNonTerrain(spawnHits, count) &&
                IsRivalSpaceClear(pad, slot, 3f) && SpawnClear(pad);
        }

        private bool CheckLanding(int slot)
        {
            ref AarisRivalFlight flight = ref flights[slot];
            Vector3 pad = flight.destination;
            if (IsRivalSpaceClear(pad, slot, 2f) && SpawnClear(pad)) return true;
            // A blocked touchdown must yield to other arrivals while it retries.
            nextLandingProbe[slot] = transportClock + .35f;
            // Do not teleport to another district or occupy a player capsule.
            for (int n = 0; n < 2; n++)
            {
                float angle = (float)random.NextDouble() * 2f * Mathf.PI;
                Vector3 near = pad + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (9f + 8f * n);
                if (!TryLandingPad(near, slot, 18f, out Vector3 other) ||
                    Mathf.Abs(other.y - pad.y) > 2f) continue;
                flight.Divert(transportClock, other);
                break;
            }
            return false;
        }

        private IEnumerator PrewarmPassengerModels()
        {
            ResourceRequest request;
            while ((request = AarisMobileStreamingFrameGate.TryStartOptionalLoadAsync<Material>(
                "AarisRivalReadabilityMaterial", AarisMobileStreamingFrameGate.Work.RivalProxy, due: true)) == null)
                yield return null;
            yield return request;
            Material source = AarisOfflineRival.DistantRivalMaterial(request.asset as Material);
            if (source == null) yield break;
            flightPaint = new Material(source) { name = "Aaris flight colours", enableInstancing = true };
            if (flightPaint.HasProperty("_BaseColor")) flightPaint.SetColor("_BaseColor", Color.white);
            AarisOfflineRival.DistantRivalMesh();
            yield return null;
            wingMesh = BuildRivalWing();
        }

        private void CollectFlightPoses(Camera camera, out int bodies, out int wings)
        {
            // The ground roster can sample the camera in Update. A swipe,
            // lens change or drop follows in LateUpdate, before this draw.
            // Use that final view without changing the ground probe cache.
            GeometryUtility.CalculateFrustumPlanes(camera, flightFrustum);
            // Every passenger has the same world-space 10 x 8 x 10 box.
            // Expand the planes once by its projected half-extents instead
            // of passing the planes and each box to the native API.
            for (int i = 0; i < flightFrustum.Length; i++)
            {
                Vector3 n = flightFrustum[i].normal;
                flightFrustum[i].distance += 5f * (Mathf.Abs(n.x) + Mathf.Abs(n.z)) + 4f * Mathf.Abs(n.y);
            }
            bodies = wings = 0;
            Vector3 eye = camera.transform.position;
            bool haveDivePitch = false;
            Quaternion divePitch = default;
            for (int i = 0; i < plannedFlights; i++)
            {
                ref AarisRivalFlight f = ref flights[i];
                if (populatedSlots[i] || transportClock < f.exitAt) continue;
                Vector3 feet = f.Position(transportClock);
                if ((eye - feet).sqrMagnitude > 850f * 850f || !FlightInView(feet + Vector3.up * 3f)) continue;
                float open = f.openAt == f.exitAt ? 1f : Mathf.Clamp01((transportClock - f.openAt) / .6f);
                // At full span only the translation differs. Reuse the body
                // basis and leave the body buffer untouched, even on diversion.
                if (open >= 1f)
                {
                    Matrix4x4 upright = Matrix4x4.TRS(feet, f.heading, Vector3.one);
                    airborneBodies[bodies++] = upright;
                    if (transportClock < f.landAt)
                    {
                        upright.m13 += 1.3f;
                        airborneWings[wings++] = upright;
                    }
                    continue;
                }

                if (open == 0f && !haveDivePitch)
                {
                    divePitch = Quaternion.Euler(72f, 0f, 0f);
                    haveDivePitch = true;
                }
                Quaternion pose = f.heading * (open == 0f ? divePitch :
                    Quaternion.Euler(72f * (1f - open), 0f, 0f));
                airborneBodies[bodies++] = Matrix4x4.TRS(feet, pose, Vector3.one);
                if (open > 0f && transportClock < f.landAt)
                    airborneWings[wings++] = Matrix4x4.TRS(feet + Vector3.up * 1.3f,
                        f.heading, Vector3.one * open);
            }
        }

        private bool FlightInView(Vector3 center)
        {
            for (int i = 0; i < flightFrustum.Length; i++)
                if (flightFrustum[i].GetDistanceToPoint(center) < 0f) return false;
            return true;
        }

        private void DrawFlights()
        {
            if (plannedFlights == 0 || spawnComplete || flightPaint == null) return;
            Camera camera = RivalCameraForFrame();
            if (camera == null) return;
            CollectFlightPoses(camera, out int bodies, out int wings);
            if (bodies == 0) return;
            var render = new RenderParams(flightPaint) {
                camera = camera, shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false, lightProbeUsage = LightProbeUsage.Off
            };
            DrawBatch(render, AarisOfflineRival.DistantRivalMesh(), airborneBodies, bodies);
            if (wings == 0 || wingMesh == null) return;
            DrawBatch(render, wingMesh, airborneWings, wings);
        }

        private static void DrawBatch(RenderParams render, Mesh mesh, Matrix4x4[] poses, int count)
        {
            if (SystemInfo.supportsInstancing)
                Graphics.RenderMeshInstanced(render, mesh, 0, poses, count);
            else
                for (int i = 0; i < count; i++) Graphics.RenderMesh(render, mesh, 0, poses[i]);
        }

        // One shared, two-sided curved parafoil with four suspension lines.
        // No per-passenger Renderers, rope hierarchies or physics callbacks.
        private static Mesh BuildRivalWing()
        {
            var vertices = new List<Vector3>(96);
            var colors = new List<Color32>(96);
            var triangles = new List<int>(144);
            void Panel(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color32 color)
            {
                int first = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                for (int i = 0; i < 4; i++) colors.Add(color);
                triangles.Add(first); triangles.Add(first + 1); triangles.Add(first + 2);
                triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 3);
            }
            Vector3 Edge(float x, float z) => new Vector3(x, 4.6f - .0875f * x * x + z * .11f, z);
            var orange = new Color32(242, 108, 40, 255);
            var cream = new Color32(245, 226, 184, 255);
            var ink = new Color32(38, 54, 74, 255);
            for (int i = -4; i < 4; i++)
            {
                Color32 color = i == -4 || i == 3 ? ink : i == -2 || i == 1 ? cream : orange;
                Vector3 a = Edge(i, -1.35f), b = Edge(i, 1.35f);
                Vector3 c = Edge(i + 1, 1.35f), d = Edge(i + 1, -1.35f);
                Panel(a, b, c, d, color);
                Panel(d, c, b, a, color);
            }
            for (int i = 0; i < 4; i++)
            {
                float sign = i < 2 ? -1f : 1f;
                Vector3 a = Vector3.right * (.2f * sign), b = Edge(3.8f * sign, i % 2 == 0 ? -1.3f : 1.3f);
                Vector3 width = Vector3.right * .035f;
                Panel(a, b, b + width, a + width, ink);
                Panel(a + width, b + width, b, a, ink);
            }
            var mesh = new Mesh { name = "Aaris passenger parafoil" };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
