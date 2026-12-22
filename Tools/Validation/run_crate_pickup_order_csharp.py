"""Run the production crate selector with deterministic inventory and sight lines."""
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
SOURCE = (ROOT / "Assets/AarisWorld/Scripts/AarisDeathCrateWorld.cs").read_text()
# Include any ordering helpers between the LOS implementation and Nearest.
START = SOURCE.index("\n        }", SOURCE.index("private bool ReachableForActor(")) + 10
END = SOURCE.index("\n        }", SOURCE.index("private Drop Nearest(")) + 10

FIXTURE = r"""
using System;
using System.Collections.Generic;
using System.Linq;
using Mathf = System.Math;

struct Vector3 {
    public float x, y;
    public int id;
    public float sqrMagnitude => x*x + y*y;
    public static Vector3 operator -(Vector3 a, Vector3 b) =>
        new Vector3 { x = a.x - b.x, y = a.y - b.y };
}
class AarisOfflineTacticalHUD { public bool CanReceiveDeathCrateMedkits; }
class AarisOfflineHealth { public bool CanEquipSupplyHelmet, CanEquipSupplyVest; }
class AarisWeaponInventory {
    public bool CanPickupDeathCrateGun;
    public bool CanReceiveDeathCrateAmmo(string gun) => gun == "compatible";
}
class Player {
    public AarisOfflineHealth health = new AarisOfflineHealth();
    public AarisWeaponInventory inventory = new AarisWeaponInventory();
    public AarisOfflineTacticalHUD medical = new AarisOfflineTacticalHUD();
    public bool TryGetComponent<T>(out T value) where T : class {
        value = health as T ?? inventory as T ?? medical as T;
        return value != null;
    }
}
class Drop {
    public bool blocked, pendingGroundSnap, supplyHelmet, supplyVest;
    public string gun;
    public int lastPickupProbe, medkits, looseAmmo;
    public Vector3 position;
    public bool HasContent => gun != null || medkits > 0 || supplyHelmet || supplyVest;
}
class Test {
    List<Drop> drops = new List<Drop>();
    Player player = new Player();
    List<int> rays = new List<int>(102);
    bool Reachable(Vector3 point, Vector3 to) {
        rays.Add(to.id);
        return !drops[to.id].blocked;
    }
    /* PRODUCTION */

    bool CanTake(Drop d) =>
        d.medkits > 0 && player.medical.CanReceiveDeathCrateMedkits ||
        d.supplyHelmet && player.health.CanEquipSupplyHelmet ||
        d.supplyVest && player.health.CanEquipSupplyVest ||
        d.gun != null && (player.inventory.CanPickupDeathCrateGun ||
            d.looseAmmo > 0 && d.gun == "compatible");

    int cases;
    void Check(bool sight, bool actionable, int exclude = 0) {
        float radius = sight ? 2.55f : 48f;
        var ordered = drops.Where(d => !d.pendingGroundSnap && d.HasContent &&
            (exclude == 0 || d.lastPickupProbe != exclude) &&
            Math.Abs(d.position.y) <= 3 && d.position.sqrMagnitude < radius*radius &&
            (!actionable || CanTake(d))).OrderBy(d => d.position.sqrMagnitude);
        Drop wanted = ordered.FirstOrDefault(d => !sight || !d.blocked);
        rays.Clear();
        Drop actual = Nearest(default(Vector3), radius, sight, exclude, actionable);
        if (actual != wanted) throw new Exception("Wrong crate in case " + cases);
        if (sight) {
            int needed = 0;
            foreach (Drop d in ordered) {
                needed++;
                if (!d.blocked) break;
            }
            if (rays.Count != needed || !rays.SequenceEqual(ordered.Take(needed).Select(d => d.position.id)))
                throw new Exception("LOS probes " + rays.Count + ", expected " + needed + " in stable distance order");
        } else if (rays.Count != 0) throw new Exception("Hint checked cover");
        cases++;
    }

    void Run() {
        player.medical.CanReceiveDeathCrateMedkits = true;
        for (int i = 0; i < 102; i++)
            drops.Add(new Drop { position = new Vector3 { id=i, x=2.5f-i*.02f }, medkits=1 });
        Check(true, true);
        drops[101].blocked = true;
        Check(true, true);
        foreach (var d in drops) d.blocked = true;
        Check(true, true);
        drops[100].position.x = drops[101].position.x;
        drops[100].blocked = drops[101].blocked = false;
        Check(true, true);
        drops[100].lastPickupProbe = 7;
        Check(true, true, 7);
        Random r = new Random(619);
        for (int n = 0; n < 3000; n++) {
            drops.Clear();
            player.medical.CanReceiveDeathCrateMedkits = r.Next(2) == 0;
            player.inventory.CanPickupDeathCrateGun = r.Next(2) == 0;
            player.health.CanEquipSupplyHelmet = r.Next(2) == 0;
            player.health.CanEquipSupplyVest = r.Next(2) == 0;
            int count = r.Next(103);
            for (int i = 0; i < count; i++)
                drops.Add(new Drop {
                    position = new Vector3 { id=i, x=r.Next(-18,19)*.17f, y=r.Next(-4,5) },
                    gun=r.Next(2)==0 ? null : r.Next(2)==0 ? "compatible" : "other",
                    medkits=r.Next(2), looseAmmo=r.Next(2), lastPickupProbe=r.Next(3),
                    supplyHelmet=r.Next(5)==0, supplyVest=r.Next(5)==0,
                    pendingGroundSnap=r.Next(8)==0, blocked=r.Next(2)==0 });
            Check(true, true, 1);
            Check(true, false);
            Check(false, false);
            Check(false, true, 2);
        }
        Console.WriteLine("Crate selection and LOS order passed " + cases + " cases");
    }
    static void Main() => new Test().Run();
}
"""


def main():
    mono_dir = Path(os.environ["AARIS_UNITY_EDITOR_DATA"]) / "MonoBleedingEdge"
    mono = mono_dir / "bin/mono"
    with tempfile.TemporaryDirectory(dir="/tmp") as tmp:
        source = Path(tmp) / "Test.cs"
        source.write_text(FIXTURE.replace("/* PRODUCTION */", SOURCE[START:END]))
        subprocess.run([mono, mono_dir / "lib/mono/4.5/csc.exe", "-nologo",
                        "-langversion:latest", "-optimize+", source], cwd=tmp, check=True)
        subprocess.run([mono, "Test.exe"], cwd=tmp, check=True)


if __name__ == "__main__":
    main()
