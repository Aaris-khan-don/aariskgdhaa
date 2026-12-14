using UnityEngine;

namespace Aaris.MapReview
{
    // One value per passenger, including those outside camera range. All times
    // use the transport clock, so pausing, ejecting and culling the aircraft
    // never reschedule or skip a passenger.
    internal struct AarisRivalFlight
    {
        internal Vector3 exit, destination;
        internal float exitAt, openAt, landAt;
        internal Quaternion heading;
        private float openingHeight, diveShare;

        internal static float ExitFraction(int slot, int count, float jitter) =>
            .04f + .88f * (slot + .2f + .6f * jitter) / count;

        internal static AarisRivalFlight Plan(Vector3 start, Vector3 end, float duration,
            float fraction, Vector3 ground, float style)
        {
            Vector3 exit = Vector3.Lerp(start, end, fraction) + Vector3.down * 7f;
            Vector3 travel = ground - exit;
            float height = -travel.y;
            travel.y = 0f;
            float distance = travel.magnitude;
            // Open higher for longer cross-island glides. A short acceleration
            // phase carries into terminal freefall, then the wing slows descent.
            float canopy = Mathf.Min(height * .7f, 82f + style * 20f + Mathf.Max(0f, distance - 420f) * .34f);
            float diveSeconds = (height - canopy) / (39f + style * 12f) + .65f;
            float glideSeconds = canopy / (8.5f + style * 2f);
            float jump = fraction * duration;
            return new AarisRivalFlight {
                exit = exit, destination = ground, exitAt = jump, openAt = jump + diveSeconds,
                landAt = jump + diveSeconds + glideSeconds, openingHeight = canopy,
                diveShare = diveSeconds * 2f / (diveSeconds * 2f + glideSeconds),
                heading = Quaternion.LookRotation(distance > .01f ? travel : end - start)
            };
        }

        internal Vector3 Position(float time)
        {
            if (time <= exitAt) return exit;
            if (time >= landAt) return destination;
            float t, y;
            if (time < openAt)
            {
                float elapsed = time - exitAt, seconds = openAt - exitAt;
                float acceleration = Mathf.Min(1.3f, seconds);
                float progress = (elapsed < acceleration ? .5f * elapsed * elapsed / acceleration :
                    elapsed - .5f * acceleration) / (seconds - .5f * acceleration);
                y = Mathf.Lerp(exit.y, destination.y + openingHeight, progress);
                t = diveShare * (elapsed / seconds);
            }
            else
            {
                float glide = (time - openAt) / (landAt - openAt);
                y = destination.y + openingHeight * (1f - glide);
                // Brake before the pad, then descend vertically for the
                // last tenth so a slope beside the pad cannot clip the pilot.
                float approach = Mathf.Clamp01(glide / .9f);
                t = Mathf.Lerp(diveShare, 1f, approach * (2f - approach));
            }
            Vector3 result = Vector3.Lerp(exit, destination, t);
            result.y = y;
            return result;
        }

        // A vehicle or another fighter can occupy a previously clear pad.
        // Continue the same flight from its current pose to a nearby free pad.
        internal void Divert(float now, Vector3 ground)
        {
            exit = Position(now);
            Vector3 travel = ground - exit;
            travel.y = 0f;
            heading = Quaternion.LookRotation(travel);
            destination = ground;
            exitAt = openAt = now;
            landAt = now + Mathf.Max(1f, travel.magnitude / 9f);
            openingHeight = exit.y - ground.y;
            diveShare = 0f;
        }
    }
}
