#!/usr/bin/env python3
"""Execute the entire production admission gate with controlled Unity API stubs.

Tests Android, Editor and desktop preprocessor variants. No Unity Editor,
native import timing, asset rendering or physical phone FPS is certified.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from run_runtime_native_work_csharp import braced

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / 'Assets/AarisWorld/Scripts'


def rival_pacing_fixture(director):
    """Inject the actual heap, Android turn clock and patrol into the replay."""
    pacing = (SRC / 'AarisOfflineBRDirector.MatchPacing.cs').read_text()
    encounters = (SRC / 'AarisOfflineBRDirector.Encounters.cs').read_text()
    architecture = (SRC / 'AarisNearbyColliders.Architecture.cs').read_text()
    fixture = (ROOT / 'Tools/Validation/RivalPacingTests.cs').read_text()

    def section(source, first, after):
        start = source.index(first)
        return source[start:source.index(after, start)]

    parts = {
        '/* RIG_ADMISSION */': section(director, 'private int lastDetailedRigFrame =',
                                       'private Quaternion lastRivalWakeRotation;'),
        '/* THREAT_STATE */': section(director, 'private AarisOfflineRival attackerOne,',
                                      'private readonly bool[] populatedSlots'),
        '/* THREAT_SCAN */': braced(director, 'private void RefreshPlayerAttackers()'),
        '/* ALTERNATE_SIGHT */': section(director, 'internal bool HasSightToRival(',
                                         'private bool HasSightTo('),
        '/* MUZZLE */': section(director, 'private bool MuzzlePathClear(',
                                'private void OnDamaged('),
        '/* SEARCH */': 'private struct ContactSearch {' + braced(encounters, 'private struct ContactSearch') + '}',
        '/* FOOTWORK */': 'private struct CombatStep {' + braced(encounters, 'private struct CombatStep') + '}',
        '/* SIGHT_TURNS */': section(pacing, 'private struct SightTurn',
                                     'public int PacingTickCount'),
        '/* HEAP */': section(director, 'private readonly bool[] dormantRivalSlots',
                              'public void TickDormantRivals(float now)'),
        '/* SWEEP */': braced(director, 'private void TickDormantRivals(float now,'),
        '/* BUDGET */': section(director, 'internal static bool RequiresFrameMotion(',
                                'internal void TickDormantFromDirector('),
        '/* NEXT_TURN */': section(director, 'float nextTick = (Mathf.Floor((now - farSimulationPhase)',
                                   '#else'),
        '/* PATROL_PROGRESS */': section(director, 'private struct PatrolProgress',
                                         'private PatrolProgress patrolProgress;'),
        '/* PATROL_CORNERS */': section(architecture, 'private static int OutsideFaces(',
                                        'internal bool TryFindArchitecturalRoute('),
        '/* PATROL_STATE */': section(pacing, 'private readonly Vector3[] strategicWaypoints',
                                      'private readonly int[] supplyResponders'),
        '/* PATROL */': section(pacing, 'public bool TryGetStrategicWaypoint(',
                                'internal bool TryTakeSupplyForRival('),
        '/* DISTANCE */': braced(pacing, 'private static float HorizontalDistanceSquared('),
    }
    for marker, source in parts.items():
        assert fixture.count(marker) == 1, marker
        fixture = fixture.replace(marker, source)
    return fixture


def fixture_source():
    runtime = (SRC / 'AarisMobileRuntime.cs').read_text()
    fixture = (ROOT / 'Tools/Validation/StreamingAdmissionTests.cs').read_text()
    # Run the actual GPU-name policy too, including vendor aliases and exact
    # model boundaries. Do not substitute a Python mirror or a fake detector.
    methods = (
        'private static bool IsBudgetAndroidGpu()',
        'private static bool IsAdreno610(string gpu)',
        'internal static bool UseConstrainedGpuStreamingBudget()',
        'private static bool HasExactGpuModel(string description, string model)',
    )
    production = '\n'.join(signature + ' {' + braced(runtime, signature) + '}'
                           for signature in methods)
    assert fixture.count('/* GPU_POLICY */') == 1
    frame_loop = (SRC / 'AarisMobileFrameLoop.cs').read_text()
    player = (SRC / 'AarisThirdPersonPlayer.cs').read_text()
    aim = (
        'internal static bool TryFinishLook(Touch sample, Vector2 previous, out Vector2 delta)',
        'internal static Vector2 ResolveAimDrag(Vector2 look, Vector2 fire)',
    )
    assert fixture.count('/* AIM_METHODS */') == 1
    fixture = fixture.replace('/* AIM_METHODS */', '\n'.join(
        signature + ' {' + braced(player, signature) + '}' for signature in aim))
    hud = (SRC / 'AarisHudButton.cs').read_text()
    samples = hud.index('private static readonly Touch[] frameTouches')
    fixture = fixture.replace('/* FRAME_TOUCH */', hud[samples:hud.index('internal static bool ContinuesPress(', samples)])
    assert fixture.count('/* READ_GESTURE */') == 1
    fixture = fixture.replace('/* READ_GESTURE */', braced(frame_loop, 'private static void ReadGesture()'))
    loot = (SRC / 'AarisWeaponLootWorld.cs').read_text()
    fixture = fixture.replace('/* RETIRE_FAR_PICKUP */', braced(loot, 'private bool RetireDeferredPickup('))
    assert fixture.count('/* EMERGENCY_EQUIP */') == 1
    fixture = fixture.replace('/* EMERGENCY_EQUIP */', braced(loot, 'private void TryLastResortStarterEquip()'))
    refresh = loot.index('private const int StreamFramesPerRefresh')
    fixture = fixture.replace('/* LOOT_WINDOW_SIZE */', loot[refresh:loot.index(';', refresh) + 1])
    tick = braced(loot[loot.index('public sealed class AarisWeaponLootWorld'):], 'private void Update()')
    fixture = fixture.replace('/* LOOT_WINDOW */', tick[tick.index('if (streamFramesRemaining > 0)'):])
    flight = (SRC / 'AarisOfflineDrop.cs').read_text()
    view = flight.index('private static bool UseHighView(')
    fixture = fixture.replace('/* HIGH_VIEW */', flight[view:flight.index(';', view) + 1])
    tactical = (SRC / 'AarisOfflineTacticalHUD.cs').read_text()
    placement = braced(tactical, 'private bool TrySpawnMedicalCase(')
    # Stop at the first terrain access. The fixture counts entries into placement,
    # not simulated raycasts or estimated milliseconds.
    placement = placement[:placement.index('if (medicalTerrains == null')]
    fixture = fixture.replace('/* CASE_PROBE */', braced(tactical, 'private bool CanProbeMedicalPlacement('))
    fixture = fixture.replace('/* BEFORE_FLOOR */', placement)
    supplies = (SRC / 'AarisSupplyGeometry.cs').read_text()
    pending = supplies.index('private static readonly Dictionary<string, ResourceRequest>')
    fixture = fixture.replace('/* ROOM_REQUESTS */', supplies[pending:supplies.index('private static bool PrepareFinish()')])
    leaves = (SRC / 'AarisFallingLeaves.cs').read_text()
    defer = leaves.index('private static bool DeferWind(')
    fixture = fixture.replace('/* DEFER_WIND */', leaves[defer:leaves.index(';', defer) + 1])
    fixture = fixture.replace('/* FLIGHT_RETIRE */', braced(flight, 'private bool TryReserveRetirement('))
    quality_admission = 'private bool TryClaimWorldBudgetWork(bool due)'
    assert fixture.count('/* QUALITY_ADMISSION */') == 1
    fixture = fixture.replace('/* QUALITY_ADMISSION */',
        quality_admission + ' {' + braced(runtime, quality_admission) + '}')
    # Keep the real scheduling guard and retry counters, stopping just before
    # the world objects are activated. The fixture controls site acceptance.
    drop = (SRC / 'AarisTacticalAirdrop.cs').read_text()
    constants_start = drop.index('private const int MaximumDrops')
    constants_end = drop.index('#if UNITY_EDITOR || DEVELOPMENT_BUILD', constants_start)
    schedule = braced(drop, 'public bool TryScheduleDrop(float elapsed)')
    fixture = fixture.replace('/* AIRDROP_CONSTANTS */', drop[constants_start:constants_end])
    fixture = fixture.replace('/* AIRDROP_SEARCH */', schedule[:schedule.index('if (supplyId != 0)')])
    fixture = fixture.replace('/* AIRDROP_UPDATE */', braced(drop, 'private void Update()'))
    director = (SRC / 'AarisOfflineBRDirector.cs').read_text()
    vehicles = (SRC / 'AarisVehicleWorld.cs').read_text()
    expiry = vehicles.split('parkedCache[0].expiresAt <= now', 1)[1]
    expiry = expiry[expiry.index('if (now >= parkedCacheAllowedAt)'):expiry.index('using var expiryTimer')]
    streamer = (SRC / 'AarisAdditiveChunkStreamer.cs').read_text()
    index_slice = braced(streamer, 'private void BuildSpatialIndexSlice()')
    after_shared = streamer.split('if (sharedSceneCompletionFrame == Time.frameCount) return;', 1)[1]
    district_poll = after_shared.split('#endif', 1)[1].split('if (now < nextTransitionAt)', 1)[0]
    index_guard = index_slice.split('#if UNITY_ANDROID && !UNITY_EDITOR', 1)[1].split('#endif', 1)[0]
    poll = vehicles.split('private void Update()', 1)[1].split('PumpAuthoredBodyLoads();', 1)[1]
    queries = (SRC / 'AarisOfflineRival.HeadQueries.cs').read_text()
    query_body = braced(queries, 'private bool PrepareRivalQuery(int slot)')
    # Replace only native GameObject/PhysX construction. Keep Android
    # admission, per-slot reuse and timing feedback from the production body.
    start = query_body.index('var node = new GameObject(')
    end = query_body.index('#if UNITY_ANDROID', start)
    query_body = query_body[:start] + 'rivalHeadQueries[slot] = new object(); created++;\n' + query_body[end:]
    constants = []
    for name in ('ReceiverRetireDistance', 'ReceiverRetireAfterSeconds'):
        start = director.index('private const float ' + name + ' =')
        constants.append(director[start:director.index(';', start) + 1])
    for marker, content in {
        '/* WORLD_PRESSURE */': braced((SRC / 'AarisMobileWorldBudget.cs').read_text(),
                                      'internal struct Pressure'),
        '/* BODY_IMPORT_STAGE */': braced(vehicles, 'private enum BodyImportStage'),
        '/* BODY_PUMP */': braced(vehicles, 'private void PumpAuthoredBodyLoads()'),
        '/* VEHICLE_STAGE */': braced(vehicles, 'private struct StagedBody'),
        '/* VEHICLE_BUILD_WINDOW */': braced(vehicles, 'private struct VehicleBuildWindow'),
        '/* VEHICLE_PUBLISH */': braced(vehicles, 'private void PublishConvertedBody('),
        '/* VEHICLE_COMPLETE */': braced(vehicles, 'private void CompleteBodyMaterialPrewarm('),
        '/* VEHICLE_POLL */': braced(vehicles, 'private bool ShouldPollVehicles('),
        '/* VEHICLE_STAGE_FIT */': braced(vehicles, 'private bool CanStageFit('),
        '/* VEHICLE_EXPIRY */': expiry.replace('parkedCache[0].expiresAt', 'expiresAt'),
        '/* INDEX_GUARD */': index_guard,
        '/* DISTRICT_POLL */': district_poll,
        '/* RESIDENT_CLOCK */': braced(poll, 'if (paceVehicleTransitions)'),
        '/* RESIDENT_CHECK */': braced(vehicles, 'private bool CanUseResidentModel('),
        '/* PREPARE_QUERY */': query_body,
        '/* OPENING_QUERIES */': braced(queries, 'private IEnumerator PrewarmRivalHeadQueries()'),
        '/* ADMIT_ROSTER */': braced(director, 'private bool CanAttemptRivalSpawn()'),
        '/* RECEIVER_WAKE */': braced(director, 'if (needsPhysicalReceiver && capsule == null)'),
        '/* RECEIVER_RETIREMENT_POLICY */': '\n'.join(constants),
        '/* RECEIVER_RETIREMENT_BODY */': braced(director, 'private void RetireUnusedPhysicalReceiver('),
    }.items():
        assert fixture.count(marker) == 1, marker
        fixture = fixture.replace(marker, content)
    return fixture.replace('/* GPU_POLICY */', production) + '\n' + rival_pacing_fixture(director)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--emit', type=Path)
    args = parser.parse_args()
    fixture = fixture_source()
    if args.emit:
        args.emit.write_text(fixture)
        return
    editor_data = os.environ.get('AARIS_UNITY_EDITOR_DATA')
    if editor_data:
        editor = Path(editor_data)
        mono = editor / 'MonoBleedingEdge/bin/mono'
        compiler = [str(mono), str(editor / 'MonoBleedingEdge/lib/mono/4.5/csc.exe')]
    else:
        mono, mcs = shutil.which('mono'), shutil.which('mcs')
        if not mono or not mcs:
            raise SystemExit('Install mono-mcs or set AARIS_UNITY_EDITOR_DATA')
        compiler = [mcs]
    with tempfile.TemporaryDirectory(prefix='aaris-streaming-admission-') as directory:
        path = Path(directory)
        gate = path / 'gate.cs'
        gate.write_text((SRC / 'AarisMobileStreamingFrameGate.cs').read_text())
        harness = path / 'fixture.cs'
        harness.write_text(fixture)
        for name, defines in (('android', 'UNITY_ANDROID'),
                              ('editor', 'UNITY_ANDROID,UNITY_EDITOR'),
                              ('desktop', None)):
            executable = path / (name + '.exe')
            command = compiler + ['-nologo', '-langversion:latest', '-optimize+',
                                  '-out:' + str(executable)]
            if defines:
                command.append('-define:' + defines)
            subprocess.run(command + [str(gate), str(harness)], check=True, timeout=60)
            subprocess.run([str(mono), str(executable)], check=True, timeout=60)


if __name__ == '__main__':
    main()
