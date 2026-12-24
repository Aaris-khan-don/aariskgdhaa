#!/usr/bin/env python3
"""Execute actual production bodies in controlled C# fixtures, without Unity.

Architectural dispatch uses the same explicit world-box test provider as the
bounded probe fixture; this does not model production transformed-box physics.
"""
import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / 'Assets/AarisWorld/Scripts'


def braced(text, anchor):
    start = text.index('{', text.index(anchor))
    depth = 0
    # These narrow production bodies contain no brace characters in strings.
    for i in range(start, len(text)):
        if text[i] == '{':
            depth += 1
        elif text[i] == '}':
            depth -= 1
            if not depth:
                return text[start+1:i]
    raise ValueError('Unclosed C# body')


def fixture_source():
    nearby = (SRC / 'AarisNearbyColliders.cs').read_text()
    offset = 'private static void HorizontalOffset(Bounds bounds, Vector3 position, out float dx, out float dz)'
    refresh = braced(nearby, 'private void RefreshWithVehicleBounds(bool forcePhysicsSync)')
    probe = braced(nearby, 'internal bool HasPotentialInactiveObstacle(')
    expressions = re.findall(r'if \((worldBounds\[i\]\.Intersects\(probe\)[\s\S]*?)\)\s*return true;', probe)
    assert len(expressions) == 2 and expressions[0].split() == expressions[1].split()
    architecture = braced((SRC / 'AarisNearbyColliders.Architecture.cs').read_text(),
                         'private bool ArchitecturalBoundsBlocked(int index, Bounds probe)')
    shapes = (SRC / 'AarisArchitecturalCover.cs').read_text()
    start = shapes.index('private static float Reciprocal(')
    ray_filter = shapes[start:shapes.index('{', shapes.index('private static bool MayCross(', start))]
    ray_filter += '{' + braced(shapes, 'private static bool MayCross(') + '}'
    cover_template = (ROOT / 'Tools/Validation/BoundedColliderProbeTests.cs').read_text()
    cover = ('internal sealed class AarisArchitecturalCover\n{' +
             braced(cover_template, 'internal sealed class AarisArchitecturalCover') + '\n}')
    director = (SRC / 'AarisOfflineBRDirector.cs').read_text()
    presentation = (SRC / 'AarisOfflineRival.Presentation.cs').read_text()
    feedback = (SRC / 'AarisCombatFeedbackHUD.cs').read_text()
    tactical = (SRC / 'AarisTacticalAwareness.cs').read_text()
    enemies = (SRC / 'AarisTacticalAwareness.Enemies.cs').read_text()
    encounter = (SRC / 'AarisOfflineBRDirector.Encounters.cs').read_text()
    focus = encounter[encounter.index('internal bool HasPriority('):encounter.index('        // Only inspect actions')]
    styles = encounter[encounter.index('internal enum Approach'):encounter.index('private Approach approach;')]
    buffers = (SRC / 'AarisOfflineBRDirector.CombatBuffers.cs').read_text()
    heap = 'internal struct CoverOption {' + braced(buffers, 'internal struct CoverOption') + '}'
    hunt = [focus, styles, heap]
    for signature in ('internal static float WakeRotationDot(float verticalScale)',
                      'internal static bool ScopedEyeMoved(float verticalScale, Vector3 eye, Vector3 previous)',
                      'internal static bool SameWakeProjection(Matrix4x4 view, Matrix4x4 scheduled, float elapsed)',
                      'public bool TryGetBounty(out Vector3 position, out int number)',
                      'internal bool TryGetEngagedRival(int slot, out Vector3 position)',
                      'internal bool TryGetSeparateShooter(int sourceId, out AarisOfflineRival source)',
                      'private void AcquireBounty()', 'private void SelectNearestBounty()',
                      'private bool IsPlayerKill(GameObject killer)',
                      'internal void RemoveRival(AarisOfflineRival rival)',
                      'internal static bool MayCrossReticle(Ray ray, float range)'):
        hunt.append(signature + '\n{' + braced(director, signature) + '\n}')
    for source, signature in (
        (feedback, 'internal static bool MayRetainAim(Ray ray, Vector3 feet, float range, float coneDegrees)'),
        (enemies, 'internal static Vector2 SeparateEnemyCues(Vector2 at, Vector2 first, Vector2 centre)'),
        (tactical, 'internal static bool PlaceDistanceBelow(Vector2 direction, bool wasBelow)'),
        (tactical, 'internal static Vector2 PlaceHuntGuide(Vector2 head, Vector2 centre, Vector2 limit, ref bool below)'),
    ):
        hunt.append(signature + '\n{' + braced(source, signature) + '\n}')
    live_start = director.index("internal bool HasLivePlayerEncounter =>")
    live = director[live_start:director.index(';', live_start) + 1]
    gait = []
    for source, signature in (
        (director, 'private void UpdateAnimationBlend(float wanted, float dt)'),
        (presentation, 'private void ApplyRivalGait(float speed, float dt, bool snap)'),
        (presentation, 'private void TickRivalLocomotion(Vector3 actualTravel, float dt)'),
        (presentation, 'private void SampleRivalGait()'),
    ):
        gait.append(signature + '\n{' + braced(source, signature) + '\n}')
    player = (SRC / 'AarisThirdPersonPlayer.cs').read_text()
    motor = []
    hud = (SRC / 'AarisHudButton.cs').read_text()
    samples = hud.index('private static readonly Touch[] frameTouches')
    motor.append(hud[samples:hud.index('internal static bool ContinuesPress(', samples)])
    assert 'distance = UpwardOrbitDistance(distance, sightLine.y);' in player
    assert 'Vector3 wanted = shoulder - sightLine * distance;' in player
    for signature in (
        'internal static Vector2 FloatingStick(Vector2 point, ref Vector2 origin)',
        'internal static Vector2 StickIntent(Vector2 raw)',
        'internal static Vector2 MoveLook(Touch sample, ref Vector2 previous)',
        'internal static bool TryFinishLook(Touch sample, Vector2 previous, out Vector2 delta)',
        'internal static float UpwardOrbitDistance(float distance, float forwardY)',
        'private Vector3 IntegratePlanarStep(Vector3 desiredVelocity, bool airborneIntent, float dt)',
        'private Vector3 AdvanceVelocity(Vector3 target, float response, float dt)',
        'internal static Vector3 IntegrateVelocity(ref Vector3 horizontalVelocity,\n            Vector3 target, float response, float dt)',
    ):
        motor.append(signature + '\n{' + braced(player, signature) + '\n}')
    drop = (SRC / 'AarisOfflineDrop.cs').read_text()
    lift = 'private const float SupportRayLift ='
    motor.append(drop[drop.index(lift):drop.index(';', drop.index(lift)) + 1])
    probe = 'private static float SupportProbeLength(float playerY, float support, float rayLength)'
    motor.append(probe.replace('private', 'internal') + '\n{' + braced(drop, probe) + '\n}')
    look = 'private void ReadLookInput()'
    motor.append(look + '\n{' + braced(drop, look) + '\n}')
    # Touchdown happens after ReadLookInput, before the flight camera can
    # consume its drag. Exercise the real transfer and single-use dequeue.
    def segment(body, start, stop):
        i = body.index(start)
        return body[i:body.index(stop, i)]

    transfer = segment(braced(drop, 'private void RestoreFootControls()'),
                       'footMotor.PrepareAerialCameraHandoff', 'if (carryMove)')
    flight_step = segment(braced(drop, 'private void LateUpdate()'),
                          'Vector3 next = phase == DropPhase.InPlane', 'view.transform.position = next;')
    take = segment(braced(player, 'private void PlaceCamera(bool instant)'),
                   'float swipe = pendingOrbitYaw;', 'if (followCamera == null)')
    for signature in ('public static Vector2 SwipeDegrees(Vector2 pixels, int screenHeight)',
                      'public void PrepareAerialCameraHandoff(float lookYaw, float lookPitch)',
                      'internal void CarryLandingSwipe(float yawDelta, float previousPitch)'):
        motor.append(signature + '\n{' + braced(player, signature) + '\n}')
    sink = 'internal static float IntegrateSink(ref float speed, float target, float rate, float dt)'
    motor.append(sink + '\n{' + braced(drop, sink) + '\n}')
    template = (ROOT / 'Tools/Validation/RuntimeNativeWorkTests.cs').read_text()
    queue = (SRC / 'AarisTacticalSoundQueue.cs').read_text()
    for marker, text in {
        '/* SOUND_QUEUE */': queue[queue.index('namespace Aaris.MapReview'):],
        '/* COVER_RAY_FILTER */': ray_filter,
        '/* HORIZONTAL_OFFSET */': offset.replace('private', 'internal') + '\n{' + braced(nearby, offset) + '\n}',
        '/* GRID_BODY */': braced(refresh, 'foreach (int i in entries)'),
        '/* OVERSIZED_BODY */': braced(refresh, 'foreach (int i in oversizedIndices)'),
        '/* PROBE_EXPRESSION */ false': expressions[0],
        '/* ARCHITECTURAL_BOUNDS_BODY */': architecture,
        '/* CONTROLLED_ARCHITECTURAL_COVER */': cover,
        '/* HUNT_METHODS */': '\n'.join(hunt),
        '/* LIVE_ENCOUNTER */': live,
        '/* GAIT_METHODS */': '\n'.join(gait),
        '/* PLAYER_STEP_METHODS */': '\n'.join(motor),
        '/* APPLY_FLIGHT_DRAG */': braced(drop, 'private void ApplyLookDrag(Vector2 pixels)'),
        '/* LANDING_TRANSFER */': transfer,
        '/* FLIGHT_CAMERA_STEP */': flight_step,
        '/* TERRAIN_TOUCHDOWN */': drop[drop.index(lift):drop.index(';', drop.index(lift)) + 1] + '\n' + '\n'.join(
            signature + '\n{' + braced(drop, signature) + '\n}'
            for signature in ('private struct FlightTile',
                              'private bool TryNativeTerrainTouchdown(Vector3 beforeMove)',
                              'private static bool IsTerrainHole(TerrainData data, float u, float v)',
                              'private static bool HasSolidTerrainCell(Terrain tile, TerrainData data, float u, float v)',
                              'private float TerrainSupportElevation(Vector3 position)',
                              'private Vector3 ClampCameraAboveTerrain(Vector3 point)', probe)),
        '/* TAKE_SWIPE */': take,
    }.items():
        assert template.count(marker) == 1, marker
        template = template.replace(marker, text)
    return template


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--emit', type=Path)
    args = parser.parse_args()
    source = fixture_source()
    if args.emit:
        args.emit.write_text(source)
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
    with tempfile.TemporaryDirectory(prefix='aaris-runtime-work-unit-') as directory:
        path = Path(directory)
        (path / 'fixture.cs').write_text(source)
        executable = path / 'fixture.exe'
        subprocess.run(compiler + ['-nologo', '-langversion:latest', '-optimize+',
                       '-out:' + str(executable), str(path / 'fixture.cs')],
                       check=True, timeout=60)
        subprocess.run([str(mono), str(executable)], check=True, timeout=60)


if __name__ == '__main__':
    main()
