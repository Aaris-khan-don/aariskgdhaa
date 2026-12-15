from pathlib import Path
import unittest
ROOT = Path(__file__).resolve().parents[2]
D = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs").read_text()
C = (ROOT / "Assets/AarisWorld/Scripts/AarisDeathCrateWorld.cs").read_text()
F = (ROOT / "Assets/AarisWorld/Scripts/AarisOfflineBRDirector.CombatFallback.cs").read_text()

class MasterCombatPooling(unittest.TestCase):
    def test_feedback_prebuilt_before_elimination(self):
        create = D.split("private void CreateStatus()", 1)[1].split("private void CreateBoundary()", 1)[0]
        self.assertIn("EnsureRecentKillFeed();", create)
        self.assertIn("EnsurePlayerKillBanner();", create)
        self.assertIn("recentKillFeed.gameObject.SetActive(false);", D)
        self.assertIn("playerKillBanner.SetActive(false);", D)
    def test_terminal_fallback_keeps_cached_actor_identity_and_ui_pool(self):
        report = D.split("internal void ReportRivalElimination(", 1)[1].split("private void EnsureRecentKillFeed()", 1)[0]
        self.assertIn("PublishFallbackElimination(killer, victim, localKill, headshot);", report)
        self.assertNotIn("killer.name", report)
        self.assertNotIn("victim.name", report)
        self.assertNotIn("EnsureRecentKillFeed();", report)
        confirm = D.split("private void ShowPlayerKillConfirmation()", 1)[1].split("private void EnsurePlayerKillBanner()", 1)[0]
        self.assertIn("FallbackKillCounts[Mathf.Clamp(playerEliminations, 0, RivalCount)]", confirm)
        self.assertNotIn("EnsurePlayerKillBanner();", confirm)
        publish = F.split("private void PublishFallbackElimination(", 1)[1].split("private Text CreateFallbackKillActor(", 1)[0]
        self.assertIn("fallbackKillKiller.text = FallbackActorLabel(killer);", publish)
        self.assertIn("fallbackKillVictim.text = FallbackActorLabel(victim);", publish)
        self.assertIn("FallbackRivalLabels[Mathf.Clamp(rival.SpatialSlot", F)
        for forbidden in ("new GameObject", "Instantiate(", "Destroy(", ".ToString(", ".name"):
            self.assertNotIn(forbidden, publish)
        native = (ROOT / "Assets/AarisWorld/Editor/AarisCombatHealthConsistencyQA.cs").read_text()
        self.assertIn("FIRST_FALLBACK_KILL_DISPATCH_GC_BYTES=", native)
        self.assertIn("TERMINAL_FALLBACK_KILL_DISPATCH_GC_BYTES=", native)
        self.assertIn("end.IsFinished &&", native)
        self.assertIn('killer.text == "RIVAL 04" && target.text == "RIVAL 08"', native)
    def test_logical_crates_preallocated_and_recycled(self):
        self.assertIn("private const int RecordCapacity = 102;", C)
        self.assertIn("for (int i = 0; i < RecordCapacity; i++) unusedDrops.Push(new Drop());", C)
        spawn = C.split("internal void Spawn(", 1)[1].split("internal int SpawnSupply(", 1)[0]
        self.assertIn("private Drop CreateDrop(", spawn)
        exhausted = "if (unusedDrops.Count == 0) { PoolExhaustions++; return null; }"
        self.assertLess(spawn.index(exhausted), spawn.index("Drop record = unusedDrops.Pop();"))
        self.assertNotIn("drops.Remove", spawn)
        self.assertIn("Drop record = unusedDrops.Pop();", spawn)
        self.assertNotIn("new Drop(", spawn)
        self.assertNotIn("new AarisWeaponState(", spawn)
        self.assertIn("instance.drops.Remove(drop);\n                    instance.RecycleDrop(drop);", C)
        self.assertIn("drops.RemoveAt(i--);\n                    RecycleDrop(drop);", C)
        self.assertIn("drop.looseAmmo = drop.medkits = drop.lastPickupProbe = 0;", C)
        self.assertIn("drop.gun = null;", C)


if __name__ == "__main__":
    unittest.main()
