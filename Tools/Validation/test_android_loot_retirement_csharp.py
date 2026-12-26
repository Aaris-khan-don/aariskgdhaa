"""Run production drop lookup and Android retirement code against controlled Unity inputs."""
from pathlib import Path
import subprocess
import tempfile
import unittest

SOURCE = (Path(__file__).resolve().parents[2] /
          'Assets/AarisWorld/Scripts/AarisWeaponLootWorld.cs').read_text(encoding='utf-8')
PICKUP = (Path(__file__).resolve().parents[2] /
          'Assets/AarisWorld/Scripts/AarisWeaponPickup.cs').read_text(encoding='utf-8')


def method(signature):
    start = SOURCE.index(signature)
    end = SOURCE.index('\n        }', start)
    return SOURCE[start:end + 10]


GATE = r"""
static class AarisMobileStreamingFrameGate {
    public enum Work { LootRetirement }
    public static int claims, requests, timed;
    public static bool PaceOptionalWork, busy;
    public static bool TryClaimMeasuredWork(Work work, bool due) {
        if (!due) throw new Exception("Expired / far visuals should make progress under pressure");
        requests++;
        return !busy;
    }
    public static long Timestamp() => 1;
    public static void RecordMeasuredWork(Work work, long started) { timed++; }
    public static void ReserveNativeTeardownFrame() { claims++; }
}
"""


FIXTURE = r"""
using System;
using System.Collections.Generic;

struct Vector3 {
    public float x;
    public static Vector3 operator -(Vector3 a, Vector3 b) { return new Vector3 { x = a.x - b.x }; }
    public float sqrMagnitude => x * x;
}

static class Time { public static int frameCount; public static float timeScale = 1f; }
__GATE__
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
    public AarisOwnerDropLock ownerLock;
}
__LOCK__
class Inventory { public bool ShowWeaponControls = true, RequiresExchangeDrop; }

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
    const int MaximumUnloadsPerRefresh = 6, MaximumActiveLoot = 40;
    const float PickupDistance = AarisOwnerDropLock.PickupRadius;
    bool HasLandingAuthority = true, budgetAndroidLootStreaming = true;
    float requestPickupUntil;
    Inventory inventory = new Inventory();
    AarisWeaponPickup manualPickup, taken;
    int probes;
    bool CanReachPickup(AarisWeaponPickup p) { probes++; return !blocked.Contains(p); }
    HashSet<AarisWeaponPickup> blocked = new HashSet<AarisWeaponPickup>();
    bool TryTake(AarisWeaponPickup p) { taken = p; return true; }
    bool CommitPickup(AarisWeaponPickup p, bool automatic) { Require(automatic); return TryTake(p); }
    __CHECKS__
    __METHODS__
    void CheckSelection() {
        for (int i = 0; i < MaximumActiveLoot; i++)
            active.Add(new AarisWeaponPickup { CandidateIndex = i, position = new Vector3 { x = .05f * (i+1) } });
        RefreshPickups(default(Vector3), 10, false);
        Require(taken == active[0] && probes == 1);
        blocked.Add(active[0]);
        active[2].position = active[1].position;
        probes = 0;
        RefreshPickups(default(Vector3), 10, false);
        Require(taken == active[1] && probes == 2);
        blocked.Clear();
        active[0].CandidateIndex = -1;
        dropped.Add(new AarisDroppedWeapon { id = -1, ownerLock = new AarisOwnerDropLock(0) });
        probes = 0;
        RefreshPickups(default(Vector3), 10, false);
        Require(manualPickup == active[0] && taken == active[1] && probes == 2);
        requestPickupUntil = 11;
        RefreshPickups(default(Vector3), 10, false);
        Require(taken == active[0]);
        requestPickupUntil = 0;
        HasLandingAuthority = false;
        active[0].position = new Vector3 { x = 4f };
        probes = 0;
        Require(!RefreshPickups(default(Vector3), 10, false) && probes == 0 && manualPickup == null);
        HasLandingAuthority = true;
        active[0].position = default(Vector3);
        RefreshPickups(default(Vector3), 10, false);
        Require(manualPickup == null && taken == active[0] && probes == 1);
        inventory.RequiresExchangeDrop = true;
        foreach (var p in active) blocked.Add(p);
        probes = 0;
        Require(!RefreshPickups(default(Vector3), 10, false) && probes == 40 && manualPickup == null);
        blocked.Remove(active[39]);
        Require(!RefreshPickups(default(Vector3), 10, false) && manualPickup == active[39]);
        Time.timeScale = 0;
        probes = 0;
        Require(!RefreshPickups(default(Vector3), 10, false) && probes == 0 && manualPickup == null);
        Time.timeScale = 1;
    }
    void CheckReturnDuringDelay() {
        // A fast phone can start to miss presents long after initialization.
        budgetAndroidLootStreaming = false;
        AarisMobileStreamingFrameGate.PaceOptionalWork = true;
        for (int i = 0; i < 6; i++) {
            var p = new AarisWeaponPickup { CandidateIndex = i, position = new Vector3 { x = 80 } };
            active.Add(p);
            candidateVisuals[i] = p;
        }
        Time.frameCount = 100;
        RefreshPickups(default(Vector3), 10f, true);
        Require(farCount == 6 && active.Count == 6);
        int claims = AarisMobileStreamingFrameGate.claims;
        AarisMobileStreamingFrameGate.busy = true;
        for (int frame = 100; frame < 130; frame++) {
            Time.frameCount = frame;
            Require(!RetireDeferredPickup(default(Vector3), 10f));
            Require(farCount == 6 && active.Count == 6 && candidateVisuals[0] != null);
        }
        Require(AarisMobileStreamingFrameGate.claims == claims);
        AarisMobileStreamingFrameGate.busy = false;
        int requests = AarisMobileStreamingFrameGate.requests;
        Require(!RetireDeferredPickup(new Vector3 { x = 11f }, 11f));
        Require(farCount == 0 && active.Count == 6 && AarisMobileStreamingFrameGate.requests == requests);
        RefreshPickups(default(Vector3), 12f, true);
        for (int frame = 130; frame < 148; frame++) {
            Time.frameCount = frame;
            Require(RetireDeferredPickup(default(Vector3), 12f) == ((frame - 130) % 3 == 0));
        }
        Require(active.Count == 0 && pooled == 6 && farCount == 0);
        Require(AarisMobileStreamingFrameGate.timed == claims + 6);
    }
    void Run() {
        new Test().CheckSelection();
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
        new Test().CheckReturnDuringDelay();
    }
    public static void Main() { new Test().Run(); }
}
"""


IDLE_FIXTURE = r"""
using System;
using System.Collections.Generic;

struct Vector3 { public float x; }
struct Quaternion { public int marker; }
class Transform {
    public Vector3 position;
    public Quaternion rotation, localRotation;
    public void SetPositionAndRotation(Vector3 p, Quaternion q) { position = p; rotation = q; }
}
class GameObject {
    public bool activeSelf = true, destroyed;
    public string name;
    public Transform transform = new Transform();
    public void SetActive(bool value) { activeSelf = value; }
}
class Renderer {}
class Camera {}
class AarisWeaponSpec { public string id; }
class AarisWeaponState { public AarisWeaponSpec Spec; }
class AarisWeaponPickup {
    public GameObject gameObject = new GameObject();
    public Transform transform => gameObject.transform;
    public AarisWeaponSpec Spec => state == null ? null : state.Spec;
    public bool IsConsumed => consumed;
    public bool consumed, reserved;
    public int candidateIndex;
    public AarisWeaponState state;
    public Transform model = new Transform();
    public bool HasFloorModel => model != null;
    public Renderer[] modelRenderers = { new Renderer() };
    public float nextBeaconVisibilityCheck;
    public Camera beaconObserver;
    __REBIND__
}
static class Time { public static float unscaledTime; }
__GATE__

class IdlePool {
    __FIELDS__
    static int destroyed, assertions;
    static void Require(bool ok, string reason) {
        assertions++;
        if (!ok) throw new Exception(reason);
    }
    static void Destroy(GameObject item) {
        Require(item != null && !item.destroyed, "Missing or repeated native destroy");
        Require(AarisMobileStreamingFrameGate.claims == destroyed + 1,
            "Actual hierarchy destruction did not reserve exactly one teardown");
        item.destroyed = true;
        destroyed++;
    }
    static AarisWeaponPickup Pickup(string kind = "rifle") => new AarisWeaponPickup {
        state = new AarisWeaponState { Spec = new AarisWeaponSpec { id = kind } },
        candidateIndex = 11,
    };
    static IdlePool NewPool() {
        destroyed = AarisMobileStreamingFrameGate.claims = 0;
        Time.unscaledTime = 0f;
        return new IdlePool { idleLootCapacity = 4 };
    }
    __METHODS__

    static void Run() {
        var pool = NewPool();
        var immediate = Pickup();
        immediate.consumed = true;
        immediate.model = null;
        Require(!pool.TryRecycleConsumedVisual(immediate) && pool.idleLootVisuals.Count == 0,
            "A one-frame landing reservation must never enter the visual pool");
        var live = Pickup();
        Require(pool.TryRecycleFarVisualAndroid(live, 0f) && !live.gameObject.activeSelf,
            "Ordinary far visual did not enter the bounded inactive pool");
        pool.TrimIdleLootVisuals(17f);
        Require(pool.idleLootVisuals.Count == 1 && destroyed == 0 && AarisMobileStreamingFrameGate.claims == 0,
            "Live idle entry consumed a teardown frame");
        AarisMobileStreamingFrameGate.busy = true;
        pool.nextIdlePoolTrimAt = 18.5f;
        pool.TrimIdleLootVisuals(18f);
        Require(pool.idleLootVisuals.Count == 1 && destroyed == 0 && pool.nextIdlePoolTrimAt == 18f &&
            !pool.idlePoolTrimPending && AarisMobileStreamingFrameGate.timed == 0,
            "Denied expiry destroyed a model, invoked low-memory mode or lost the retry");
        AarisMobileStreamingFrameGate.busy = false;
        pool.TrimIdleLootVisuals(18.04f);
        Require(AarisMobileStreamingFrameGate.timed == 1, "Admitted expiry was not timed");
        Require(pool.idleLootVisuals.Count == 0 && destroyed == 1 && AarisMobileStreamingFrameGate.claims == 1,
            "TTL expiry did not destroy and fence exactly once");
        pool.TrimIdleLootVisuals(30f); pool.DrainIdleLootVisuals();
        Require(destroyed == 1 && AarisMobileStreamingFrameGate.claims == 1,
            "Empty cleanup reserved native work");

        pool = NewPool();
        live = Pickup();
        pool.idleLootVisuals.Add(new IdleLootVisual { pickup = live, expiresAt = 100f });
        pool.idleLootVisuals.Add(new IdleLootVisual { pickup = null, expiresAt = 100f });
        pool.idleLootVisuals.Add(new IdleLootVisual { pickup = Pickup(), expiresAt = 5f });
        pool.TrimIdleLootVisuals(10f);
        Require(pool.idleLootVisuals.Count == 2 && destroyed == 1,
            "Normal trim exceeded its one-entry quota");
        pool.TrimIdleLootVisuals(10f);
        Require(pool.idleLootVisuals.Count == 1 && destroyed == 1 && AarisMobileStreamingFrameGate.claims == 1,
            "An externally dead entry was fenced or retained");
        pool.TrimIdleLootVisuals(10f);
        Require(pool.idleLootVisuals.Count == 1 && !live.gameObject.destroyed,
            "Dead-entry removal retired a still-live entry");

        pool = NewPool();
        for (int i = 0; i < 4; i++) Require(pool.TryRecycleFarVisualAndroid(Pickup(), 0f), "Pool setup failed");
        Time.unscaledTime = 5f;
        AarisMobileStreamingFrameGate.busy = true;
        pool.OnLowMemory();
        Require(pool.idlePoolTrimPending && pool.poolSuppressedUntil == 50f &&
            pool.idleLootVisuals.Count == 4 && destroyed == 0 && AarisMobileStreamingFrameGate.claims == 0,
            "OS low-memory callback performed synchronous native work");
        pool.TrimIdleLootVisuals(5f);
        Require(pool.idleLootVisuals.Count == 2 && destroyed == 2 && pool.idlePoolTrimPending,
            "Low-memory trim did not preserve its two-entry quota");
        Require(!pool.TryRecycleFarVisualAndroid(Pickup(), 5f), "Low-memory trim admitted another model");
        pool.TrimIdleLootVisuals(5f);
        Require(pool.idleLootVisuals.Count == 0 && destroyed == 4 && !pool.idlePoolTrimPending,
            "Second low-memory pass did not finish the bounded pool");
        AarisMobileStreamingFrameGate.busy = false;
        Require(!pool.TryRecycleFarVisualAndroid(Pickup(), 49f), "Pool cooldown was shortened");
        Time.unscaledTime = 50f;
        Require(pool.TryRecycleFarVisualAndroid(Pickup(), 50f), "Pool did not recover after its original cooldown");
        pool.idleLootVisuals.Add(new IdleLootVisual { pickup = null });
        pool.DrainIdleLootVisuals(); pool.DrainIdleLootVisuals();
        Require(pool.idleLootVisuals.Count == 0 && destroyed == 5 && AarisMobileStreamingFrameGate.claims == 5,
            "Drain duplicated fences for dead entries or a second lifecycle callback");

        pool = NewPool();
        var consumed = Pickup(); consumed.consumed = true;
        consumed.model.localRotation = new Quaternion { marker = 13 };
        Require(!pool.TryRecycleFarVisualAndroid(consumed, 0f) && pool.TryRecycleConsumedVisual(consumed),
            "Consumed visual entered via the wrong transaction path");
        var replacement = new AarisWeaponState { Spec = consumed.Spec };
        var reused = pool.TryRentIdleVisual(replacement, 12, new Vector3 { x = 7f },
            new Quaternion { marker = 9 }, "Reused floor record");
        Require(ReferenceEquals(reused, consumed) && ReferenceEquals(reused.state, replacement) &&
            reused.candidateIndex == 12 && !reused.consumed && reused.gameObject.activeSelf &&
            reused.transform.position.x == 7f && reused.transform.rotation.marker == 9 &&
            reused.model.localRotation.marker == 13 && pool.idleLootVisuals.Count == 0 &&
            destroyed == 0 && AarisMobileStreamingFrameGate.claims == 0,
            "Successful exact-type reuse destroyed, fenced, or lost its immutable record/pose");

        pool = NewPool();
        live = Pickup();
        Require(pool.TryRecycleFarVisualAndroid(live, 0f), "Rent setup failed");
        var wrong = new AarisWeaponState { Spec = new AarisWeaponSpec { id = "sniper" } };
        Require(pool.TryRentIdleVisual(wrong, 12, default(Vector3), default(Quaternion), "wrong") == null &&
            pool.idleLootVisuals.Count == 1 && destroyed == 0 && AarisMobileStreamingFrameGate.claims == 0,
            "Different weapon type unnecessarily retired or reserved the pool");
        Time.unscaledTime = 18f;
        Require(pool.TryRentIdleVisual(new AarisWeaponState { Spec = live.Spec }, 12,
            default(Vector3), default(Quaternion), "expired") == null && destroyed == 0,
            "Rental revived or synchronously retired an expired model");
        pool.TrimIdleLootVisuals(18f);
        Require(destroyed == 1 && AarisMobileStreamingFrameGate.claims == 1, "Deferred expiration lost its fence");

        pool = NewPool();
        var good = Pickup(); var invalid = Pickup();
        pool.TryRecycleFarVisualAndroid(good, 0f);
        pool.TryRecycleFarVisualAndroid(invalid, 0f);
        invalid.model = null;
        replacement = new AarisWeaponState { Spec = good.Spec };
        Require(pool.TryRentIdleVisual(replacement, 30, default(Vector3), default(Quaternion), "invalid") == null &&
            destroyed == 1 && AarisMobileStreamingFrameGate.claims == 1 && invalid.gameObject.destroyed &&
            pool.idleLootVisuals.Count == 1 && !good.gameObject.activeSelf && good.candidateIndex == 11,
            "Failed rental continued into another native hierarchy in the teardown turn");
        Time.unscaledTime = 1f;
        Require(ReferenceEquals(pool.TryRentIdleVisual(replacement, 30, default(Vector3), default(Quaternion), "retry"), good) &&
            pool.idleLootVisuals.Count == 0 && destroyed == 1 && AarisMobileStreamingFrameGate.claims == 1,
            "Later rental could not reuse the untouched valid entry");
        pool = NewPool(); pool.idleLootCapacity = 0;
        live = Pickup();
        Require(!pool.TryRecycleFarVisualAndroid(live, 0f) && live.gameObject.activeSelf &&
            pool.TryRentIdleVisual(live.state, 12, default(Vector3), default(Quaternion), "disabled") == null &&
            destroyed == 0 && AarisMobileStreamingFrameGate.claims == 0,
            "Disabled low-RAM pool changed native hierarchy behavior");
        Console.WriteLine("PASS idle-pool production replay assertions=" + assertions);
    }
    public static void Main() { Run(); }
}
"""


class LootRetirement(unittest.TestCase):
    def test_live_ownership_and_frame_spacing(self):
        methods = '\n'.join(method(signature) for signature in (
            'private int DropIndex(', 'private AarisDroppedWeapon FindDrop(',
            'private void DeleteDrop(', 'private bool RetireDeferredPickup(',
            'private void RetireFarPickupAt(', 'private bool RefreshPickups('))
        start = SOURCE.index('private readonly List<(AarisWeaponPickup')
        checks = SOURCE[start:SOURCE.index(';', start) + 1]
        start = SOURCE.index('internal struct AarisOwnerDropLock')
        owner = SOURCE[start:SOURCE.index('\n    }', start) + 6]
        fixture = FIXTURE.replace('__CHECKS__', checks).replace('__LOCK__', owner)
        with tempfile.TemporaryDirectory(dir='/tmp') as temp:
            source = Path(temp) / 'Loot.cs'
            exe = source.with_suffix('.exe')
            source.write_text(fixture.replace('__GATE__', GATE).replace('__METHODS__', methods), encoding='utf-8')
            subprocess.run(['mcs', '-define:UNITY_ANDROID', '-out:' + str(exe), str(source)],
                           check=True, timeout=30)
            subprocess.run(['mono', str(exe)], check=True, timeout=30)

    def test_idle_expiry_low_memory_drain_and_rebind_fences(self):
        start = SOURCE.index('private const int MaximumIdleLootVisuals')
        fields = SOURCE[start:SOURCE.index('#endif', start)]
        start = PICKUP.index('internal bool RebindForStreaming(')
        rebind = PICKUP[start:PICKUP.index('        private void Update()', start)]
        methods = '\n'.join(method(signature) for signature in (
            'private void OnLowMemory()', 'private void DrainIdleLootVisuals()',
            'private void TrimIdleLootVisuals(', 'private static void DestroyIdleLootVisual(',
            'private bool TryRecycleFarVisualAndroid(', 'private bool TryRecycleLootVisualAndroid(',
            'private AarisWeaponPickup TryRentIdleVisual(', 'private bool TryRecycleConsumedVisual('))
        fixture = IDLE_FIXTURE.replace('__FIELDS__', fields).replace(
            '__METHODS__', methods).replace('__REBIND__', rebind)
        with tempfile.TemporaryDirectory(dir='/tmp') as temp:
            source = Path(temp) / 'IdleLoot.cs'
            exe = source.with_suffix('.exe')
            source.write_text(fixture.replace('__GATE__', GATE), encoding='utf-8')
            subprocess.run(['mcs', '-define:UNITY_ANDROID', '-out:' + str(exe), str(source)],
                           check=True, timeout=30)
            subprocess.run(['mono', str(exe)], check=True, timeout=30)


if __name__ == '__main__':
    unittest.main()
