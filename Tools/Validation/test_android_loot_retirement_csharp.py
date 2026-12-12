"""Run production drop lookup and Android retirement code against controlled Unity inputs."""
from pathlib import Path
import subprocess
import tempfile
import unittest

SOURCE = (Path(__file__).resolve().parents[2] /
          'Assets/AarisWorld/Scripts/AarisWeaponLootWorld.cs').read_text(encoding='utf-8')


def method(signature):
    start = SOURCE.index(signature)
    end = SOURCE.index('\n        }', start)
    return SOURCE[start:end + 10]


FIXTURE = r"""
using System;
using System.Collections.Generic;

struct Vector3 {
    public float x;
    public static Vector3 operator -(Vector3 a, Vector3 b) { return new Vector3 { x = a.x - b.x }; }
    public float sqrMagnitude => x * x;
}

static class Time { public static int frameCount; }
static class AarisMobileStreamingFrameGate {
    public static int claims;
    public static void ReserveNativeTeardownFrame() { claims++; }
}
class AarisWeaponPickup {
    public int CandidateIndex;
    public bool IsConsumed;
    public Vector3 position;
    public AarisWeaponPickup transform => this;
    public AarisWeaponPickup gameObject => this;
}
class AarisDroppedWeapon {
    public int id;
    public AarisWeaponPickup visible;
}

class Test {
    const float ReleaseMetres = 69f;
    List<AarisWeaponPickup> active = new List<AarisWeaponPickup>();
    List<AarisDroppedWeapon> dropped = new List<AarisDroppedWeapon>();
    AarisWeaponPickup[] farPickups = new AarisWeaponPickup[6], candidateVisuals = new AarisWeaponPickup[6];
    int farCount, lastPickupFrame = -1, nextRetirementFrame, destroyed, pooled;
    bool TryRecycleFarVisual(AarisWeaponPickup pickup, float now) {
        if (pickup.CandidateIndex < 0) return false;
        Require(candidateVisuals[pickup.CandidateIndex] == null);
        pooled++;
        return true;
    }
    void Destroy(AarisWeaponPickup pickup) { destroyed++; }
    static void Require(bool ok) { if (!ok) throw new Exception("Loot retirement invariant failed"); }
    __METHODS__
    void Run() {
        for (int i = 1; i <= 320; i++) dropped.Add(new AarisDroppedWeapon { id = -i * 3 });
        for (int i = 1; i <= 320; i += 2) DeleteDrop(-i * 3);
        for (int i = 0; i <= 1000; i++) {
            var result = FindDrop(-i);
            Require(i != 0 && i <= 960 && i % 6 == 0 ? result != null && result.id == -i : result == null);
        }
        for (int i = 0; i < 6; i++) {
            var item = new AarisWeaponPickup { CandidateIndex = i, position = new Vector3 { x = 80f } };
            farPickups[farCount++] = item;
            active.Add(item);
            if (i == 0) {
                item.CandidateIndex = -6;
                FindDrop(-6).visible = item;
            } else candidateVisuals[i] = item;
        }
        lastPickupFrame = Time.frameCount = 20;
        Require(!RetireDeferredPickup(default(Vector3), 0) && farCount == 6);
        farPickups[5].IsConsumed = true;
        active.Remove(farPickups[4]);
        farPickups[3].position = new Vector3 { x = 69f };
        for (int i = 21; i < 24; i++) {
            Time.frameCount = i;
            Require(RetireDeferredPickup(default(Vector3), 0));
            Require(!RetireDeferredPickup(default(Vector3), 0));
            Require(AarisMobileStreamingFrameGate.claims == i - 20);
        }
        Require(pooled == 2 && destroyed == 1 && active.Count == 2);
        Require(dropped.Count == 160 && FindDrop(-6).visible == null && farCount == 0);
        foreach (var item in farPickups) Require(item == null);
        var survivor = candidateVisuals[3];
        Require(survivor != null && active.Contains(survivor));
        farPickups[farCount++] = survivor;
        var moved = new Vector3 { x = -5f };
        for (int i = 24; i <= 26; i++) {
            Time.frameCount = i;
            Require(RetireDeferredPickup(moved, 0) == (i == 26));
        }
        Require(active.Count == 1 && pooled == 3 && destroyed == 1);
    }
    public static void Main() { new Test().Run(); }
}
"""


class LootRetirement(unittest.TestCase):
    def test_live_ownership_and_frame_spacing(self):
        methods = '\n'.join(method(signature) for signature in (
            'private int DropIndex(', 'private AarisDroppedWeapon FindDrop(',
            'private void DeleteDrop(', 'private bool RetireDeferredPickup(',
            'private void RetireFarPickupAt('))
        with tempfile.TemporaryDirectory(dir='/tmp') as temp:
            source = Path(temp) / 'Loot.cs'
            exe = source.with_suffix('.exe')
            source.write_text(FIXTURE.replace('__METHODS__', methods), encoding='utf-8')
            subprocess.run(['mcs', '-define:UNITY_ANDROID', '-out:' + str(exe), str(source)],
                           check=True, timeout=30)
            subprocess.run(['mono', str(exe)], check=True, timeout=30)


if __name__ == '__main__':
    unittest.main()
