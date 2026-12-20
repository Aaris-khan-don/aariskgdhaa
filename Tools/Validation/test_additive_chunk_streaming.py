#!/usr/bin/env python3
"""Basic source and visual-safety contracts for opt-in chunk streamer."""
from pathlib import Path

root = Path(__file__).resolve().parents[2]
scripts = root / 'Assets/AarisWorld/Scripts'
streamer = (scripts / 'AarisAdditiveChunkStreamer.cs').read_text()
policy = (scripts / 'AarisChunkStreamingPolicy.cs').read_text()
for token in ('LoadSceneAsync(path, LoadSceneMode.Additive)',
              'UnloadSceneAsync(ownedScene)', 'SceneUtility.GetBuildIndexByScenePath',
              'TryClaimOptionalModelBuild()', 'ReserveNativeTeardownFrame()',
              'states[i].externallyOwned', 'inFlight != null',
              'AarisChunkStreamingPolicy.SampleVelocity', 'AarisChunkStreamingPolicy.FirstApproach',
              'distance > exitSquared', 'float.IsPositiveInfinity(priority)'):
    assert token in streamer, token
assert 'ownedScene.handle != states[index].ownedHandle' in streamer
assert 'if (states[index].loadedByThisStreamer &&' in streamer
assert 'existing.handle == states[index].ownedHandle) return false;' in streamer
dispatch = streamer[streamer.index('private void StartOperation('):]
assert dispatch.count('AarisMobileStreamingFrameGate.RecordMeasuredWork(') == 1
assert dispatch.index('finally') < dispatch.index('if (operation == null)')
for disallowed in ('Resources.UnloadUnusedAssets(', 'WaitForCompletion(',
                   'TerrainData.treeInstances', 'QualitySettings.',
                   'transform.Find(', 'GetComponentsInChildren(', 'FindObjectsOfType('):
    assert disallowed not in streamer, disallowed
for token in ('Math.Abs(x - centerX)', 'Math.Abs(z - centerZ)',
              'speedSquared > teleportSpeed * teleportSpeed',
              'elapsed > 1.5f'):
    assert token in policy, token
# Separate streamers must not stack asynchronous scene activation/retirement
# in a budget Android frame. Non-Android Editor behavior stays unchanged.
assert 'private static AsyncOperation sharedSceneOperation;' in streamer
assert 'private static int sharedSceneCompletionFrame = -1;' in streamer
assert 'if (sharedSceneOperation != null)' in streamer
assert 'if (sharedSceneCompletionFrame == Time.frameCount) return;' in streamer
assert 'sharedSceneOperation = operation;' in streamer
assert 'ReferenceEquals(sharedSceneOperation, inFlight)' in streamer
assert streamer.index('if (sharedSceneOperation != null)') < streamer.index('if (now < nextPollAt)')
assert streamer.index('SampleMovement(now);') < streamer.index('if (inFlight != null)')
assert 'nextPollAt = nextTransitionAt;' in streamer
assert 'RuntimeInitializeOnLoadMethod' not in streamer  # no auto-bootstrap
assert 'maxSpeculativeResidentCells = 2;' in streamer
assert 'speculativeResidentCount >= speculativeLimit' in streamer
assert 'speculativeResidentCount == speculativeLimit' in streamer
assert 'bool loadIsUrgent = false;' in streamer
assert 'bool urgent = distance <= entrySquared;' in streamer
assert 'loadIsUrgent = urgent;' in streamer
assert 'if (unloadCell >= 0 && (loadCell < 0 || !loadIsUrgent))' in streamer
assert 'bool speculativeLoadBlocked = !loadIsUrgent &&' in streamer
assert 'nearestLoad > entrySquared' not in streamer
assert 'AarisMobileStreamingFrameGate.IsConstrainedDevice()' in streamer
assert 'AarisMobileStreamingFrameGate.ReservePhysicsStreamingFrame();' in streamer
assert streamer.count('AarisMobileStreamingFrameGate.ReserveNativeTeardownFrame();') == 2
# The bounded spatial-index slice must share native admission and eventual
# measured-pressure progress; a raw headroom comparison strands the index
# on slow devices and leaves every poll scanning the entire chunk manifest.
index_slice = streamer[streamer.index('private void BuildSpatialIndexSlice()'):
                       streamer.index('private void ObserveReadiness(')]
assert 'TryClaimMeasuredWork(AarisMobileStreamingFrameGate.Work.Index)' in index_slice
assert 'RemainingWorkMs(' not in index_slice
assert 'const int MaxCellsPerRenderedFrame = 24;' in index_slice
assert index_slice.index('TryClaimMeasuredWork(') < index_slice.index('Timestamp()') < index_slice.index('spatialIndex.Add(')
assert index_slice.index('spatialIndex.Add(') < index_slice.index('RecordMeasuredWork(')
update_loop = streamer[streamer.index('private void Update()'):streamer.index('private void BuildSpatialIndexSlice()')]
assert update_loop.index('if (inFlight != null)') < update_loop.index('BuildSpatialIndexSlice();')
assert update_loop.index('if (sharedSceneOperation != null)') < update_loop.index('BuildSpatialIndexSlice();')
assert update_loop.index('if (sharedSceneCompletionFrame == Time.frameCount) return;') < update_loop.index('BuildSpatialIndexSlice();')
between_polls = update_loop[update_loop.index('if (now < nextPollAt)'):
                            update_loop.index('if (now < nextTransitionAt)')]
assert between_polls.index('BuildSpatialIndexSlice();') < between_polls.index('return;')
assert 'if (inFlight == null) BuildSpatialIndexSlice();' in update_loop
assert 'int count = nearby >= 0 ? nearby : chunks.Length;' in update_loop
print('PASS: opt-in additive streaming safety/source contracts')
