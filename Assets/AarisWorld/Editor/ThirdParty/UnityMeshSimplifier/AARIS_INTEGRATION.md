# Editor-only UnityMeshSimplifier core

Upstream: https://github.com/Whinarn/UnityMeshSimplifier
Pinned commit: 53fdb3122645bcd3ad2c258235200dff3dfbaa9b
License: MIT; original LICENSE.md and Third Party Notices.md retained.
Only the simplifier and necessary helper classes are included, under Editor.
No runtime component, LOD generator, package manifest or assembly definition is installed.

Local adaptations to MeshSimplifier.cs and Internal/Vertex.cs:
- Explicit geometric boundary/extremum vertex pins, propagated through exact smart links and honored before edge collapse.
- Seam classification checks every populated UV channel, rather than UV0 only.
These changes are marked with Aaris Editor adaptation comments.

AarisVehicleQemReducer.cs is project integration code. It copies native MeshData into temporary readable component meshes, normalizes their scale/orientation, retains small/protected components, restores exact pinned positions, and validates geometric topology and bidirectional surface samples. No simplification executes in Player builds.
