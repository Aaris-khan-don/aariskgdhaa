using System.Collections;
using UnityEngine;

namespace Aaris.MapReview
{
    public sealed partial class AarisOfflineBRDirector
    {
        // A match owns exactly one scratch set per original roster slot. Physics
        // queries are synchronous, but different rivals retain their own arrays
        // so damage callbacks cannot overwrite a caller's pending query results.
        // The complete roster is prepared before Begin, four small sets/frame.
        // This is bounded managed query storage, not 100 native actor rigs.
        private sealed class RivalCombatQueries
        {
            internal readonly RaycastHit[] sight = new RaycastHit[20];
            internal readonly RaycastHit[] crowdedSight = new RaycastHit[128];
            internal readonly Collider[] cover = new Collider[24];
            internal readonly Collider[] crowdedCover = new Collider[128];
        }

        private readonly RivalCombatQueries[] rivalCombatQueries =
            new RivalCombatQueries[RivalCount];

        private IEnumerator PrewarmRivalCombatQueries()
        {
            for (int i = 0; i < rivalCombatQueries.Length; i++)
            {
                if (rivalCombatQueries[i] == null)
                    rivalCombatQueries[i] = new RivalCombatQueries();
                if ((i & 3) == 3) yield return null;
            }
        }

        internal bool TryGetRivalCombatQueries(int slot, out RaycastHit[] sight,
            out RaycastHit[] crowdedSight, out Collider[] cover,
            out Collider[] crowdedCover)
        {
            RivalCombatQueries queries = slot >= 0 && slot < rivalCombatQueries.Length
                ? rivalCombatQueries[slot] : null;
            sight = queries != null ? queries.sight : null;
            crowdedSight = queries != null ? queries.crowdedSight : null;
            cover = queries != null ? queries.cover : null;
            crowdedCover = queries != null ? queries.crowdedCover : null;
            return queries != null;
        }
    }
}
