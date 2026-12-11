#!/usr/bin/env python3
"""Keep match-owned query storage off local rival admission frames.

Source ownership gates only; native allocation and array identity evidence
belongs to AarisRivalCombatBufferQA.
"""
from pathlib import Path
import unittest

from check_android_hotloop_blocking_calls import find_matching_brace, mask_comments_and_strings

ROOT=Path(__file__).resolve().parents[2]
SRC=(ROOT/'Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs').read_text()
DIRECTOR,RIVAL=SRC.split('internal sealed partial class AarisOfflineRival',1)
POOL=(ROOT/'Assets/AarisWorld/Scripts/AarisOfflineBRDirector.CombatBuffers.cs').read_text()

def method_body(source,signature):
 clean=mask_comments_and_strings(source)
 opening=clean.index('{',clean.index(signature)+len(signature))
 return source[opening+1:find_matching_brace(clean,opening)-1]

class DistantCombatMemory(unittest.TestCase):
 def test_distant_spawn_does_not_allocate_query_arrays(self):
  for label in ('sightHits','crowdedSightHits','coverCandidates','crowdedCoverCandidates'):
   self.assertIn('[] '+label+';',RIVAL)
  init=RIVAL.split('internal void Initialize(',1)[1].split('private void EnsurePhysicalCombatBuffers()',1)[0]
  self.assertLess(init.index('virtualBody = true;'),init.index('EnsurePhysicalCombatBuffers();'))
  self.assertIn('else',init)
 def test_all_buffers_prepared_on_local_entry(self):
  helper=method_body(RIVAL,'private void EnsurePhysicalCombatBuffers()')
  self.assertIn('if (sightHits != null) return;',helper)
  pooled='if (owner != null && owner.TryGetRivalCombatQueries(spatialSlot, out sightHits, out crowdedSightHits, out coverCandidates, out crowdedCoverCandidates)) return;'
  self.assertIn(pooled,' '.join(helper.split()))
  # Standalone fixtures retain their guarded fallback, but a prepared match
  # must return its slot-owned arrays before reaching any allocation.
  for name,size,kind in [('sightHits',20,'RaycastHit'),('crowdedSightHits',128,'RaycastHit'),('coverCandidates',24,'Collider'),('crowdedCoverCandidates',128,'Collider')]:
   allocation=name+' = new '+kind+'['+str(size)+'];'
   self.assertIn(allocation,helper)
   self.assertLess(helper.index('owner.TryGetRivalCombatQueries('),helper.index(allocation))
  self.assertLess(helper.index('if (sightHits != null) return;'),helper.index('owner.TryGetRivalCombatQueries('))
  update=RIVAL.split('private void Update()',1)[1].split('private void TickVirtualCombat(',1)[0]
  self.assertLess(update.index('TickVirtualCombat(now, dt, playerPosition);'),update.index('EnsurePhysicalCombatBuffers();'))
  self.assertLess(update.index('if (capsule == null) return;'),update.index('EnsurePhysicalCombatBuffers();'))
  self.assertLess(update.index('EnsurePhysicalCombatBuffers();'),update.index('if (simulationDue && now >= nextThink)'))
 def test_bounded_slot_prewarm_finishes_before_match_begin(self):
  self.assertIn('private readonly RivalCombatQueries[] rivalCombatQueries =',POOL)
  self.assertIn('new RivalCombatQueries[RivalCount];',POOL)
  prewarm=method_body(POOL,'private IEnumerator PrewarmRivalCombatQueries()')
  self.assertIn('for (int i = 0; i < rivalCombatQueries.Length; i++)',prewarm)
  self.assertIn('if (rivalCombatQueries[i] == null) rivalCombatQueries[i] = new RivalCombatQueries();',' '.join(prewarm.split()))
  self.assertIn('if ((i & 3) == 3) yield return null;',prewarm)
  loading=method_body(DIRECTOR,'private IEnumerator PrewarmRivalVisuals()')
  self.assertLess(loading.index('yield return PrewarmRivalCombatQueries();'),loading.index('rivalVisualPrewarmComplete = true;'))
  update=method_body(DIRECTOR,'private void Update()')
  self.assertLess(update.index('if (!rivalVisualPrewarmComplete) return;'),update.index('Begin();'))
 def test_lookup_keeps_distinct_slot_storage_without_allocating(self):
  lookup=method_body(POOL,'internal bool TryGetRivalCombatQueries(')
  self.assertIn('slot >= 0 && slot < rivalCombatQueries.Length',lookup)
  self.assertIn('? rivalCombatQueries[slot] : null;',lookup)
  for name,size,kind in [('sight',20,'RaycastHit'),('crowdedSight',128,'RaycastHit'),('cover',24,'Collider'),('crowdedCover',128,'Collider')]:
   self.assertIn('internal readonly '+kind+'[] '+name+' = new '+kind+'['+str(size)+'];',POOL)
   self.assertIn(name+' = queries != null ? queries.'+name+' : null;',lookup)
  self.assertIn('return queries != null;',lookup)
  self.assertNotIn('new ',mask_comments_and_strings(lookup))
 def test_los_and_hit_callback_guards(self):
  for signature in ('private bool TryGetSightHitAndOrigin(', 'private bool MuzzlePathClear(', 'private void TrySeekTacticalCover('):
   segment=RIVAL.split(signature,1)[1].split('private ',1)[0]
   self.assertIn('EnsurePhysicalCombatBuffers();',segment)
  self.assertIn('if (virtualBody || Time.time < nextCoverQuery) return;',RIVAL)
  self.assertIn('TrySeekTacticalCover(attacker.transform.position, Time.time);',RIVAL)

if __name__=='__main__':unittest.main()
