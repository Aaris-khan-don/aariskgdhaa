#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// Authors at most two bidirectional ground-window links against the real
    /// terrain and the exact generated collision solids. No scenes, assets,
    /// walking routes or house geometry are changed by this preview helper.
    /// Native controller execution is verified separately by VaultQA.
    /// </summary>
    public static class AarisArchitecturalVaultBaker
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private delegate bool PrepareQuery(Matrix4x4 inverse, Bounds bounds);
        private delegate bool CapsuleQuery(Vector3 feet, float radius, float height);
        private delegate bool SupportQuery(Vector3 feet, float rise, float drop, out float height);

        public static AarisArchitecturalTraversal.VaultLink[] BuildLinks(string houseName,
            Matrix4x4 localToWorld, AarisBattleRoyaleHouseGeometry.Specification spec,
            AarisBattleRoyaleHouseGeometry.Result geometry, out string report)
        {
            if (spec == null || geometry == null || geometry.collision == null ||
                geometry.apertures == null || geometry.solids == null)
                throw new ArgumentException("Vault authoring requires complete reviewed house geometry.");
            var notes = new StringBuilder(houseName + ": ");
            var accepted = new List<AarisArchitecturalTraversal.VaultLink>(2);
            Terrain[] terrains = Terrain.activeTerrains;
            Vector3 up = localToWorld.MultiplyVector(Vector3.up);
            float scale = up.magnitude;
            if (!Finite(scale) || scale <= .0001f || Vector3.Dot(up / scale, Vector3.up) < .9999f ||
                Mathf.Abs(localToWorld.MultiplyVector(Vector3.right).magnitude - scale) > scale * .001f ||
                Mathf.Abs(localToWorld.MultiplyVector(Vector3.forward).magnitude - scale) > scale * .001f)
                throw new InvalidOperationException("Vault authoring requires an upright uniformly scaled house.");
            Matrix4x4 inverse = localToWorld.inverse;
            float floor = localToWorld.MultiplyPoint3x4(spec.localOrigin).y;
            float roomX = spec.style == 0 || spec.style == 5 ? -.96f : 0f;
            Vector3 room = localToWorld.MultiplyPoint3x4(spec.localOrigin + Vector3.right * (roomX / spec.scale));
            GameObject temporary = null;
            Scene preview = default;
            try
            {
                preview = EditorSceneManager.NewPreviewScene();
                temporary = new GameObject("Aaris vault authoring probe") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(temporary, preview);
                var cover = temporary.AddComponent<AarisArchitecturalCover>();
                var shapes = new AarisArchitecturalCover.BoxShape[geometry.solids.Length];
                for (int i = 0; i < shapes.Length; i++)
                {
                    var solid = geometry.solids[i];
                    shapes[i] = new AarisArchitecturalCover.BoxShape(solid.center, solid.size, solid.rotation);
                }
                cover.SetShapes(shapes);
                var prepare = (PrepareQuery)Delegate.CreateDelegate(typeof(PrepareQuery), cover,
                    typeof(AarisArchitecturalCover).GetMethod("PrepareCachedGeometry", Private));
                var capsule = (CapsuleQuery)Delegate.CreateDelegate(typeof(CapsuleQuery), cover,
                    typeof(AarisArchitecturalCover).GetMethod("OverlapsCapsulePrepared", Private));
                var support = (SupportQuery)Delegate.CreateDelegate(typeof(SupportQuery), cover,
                    typeof(AarisArchitecturalCover).GetMethod("TrySupportHeightPrepared", Private));
                if (!prepare(inverse, geometry.collision.bounds))
                    throw new InvalidOperationException("Vault authoring could not prepare the exact house solids.");

                for (int i = 0; i < geometry.apertures.Length && accepted.Count < 2; i++)
                {
                    var opening = geometry.apertures[i];
                    if (opening.kind != "window") continue;
                    Vector3 centre = localToWorld.MultiplyPoint3x4(opening.center);
                    Vector3 size = opening.size * scale;
                    float bottom = centre.y - size.y * .5f, top = centre.y + size.y * .5f;
                    if (Mathf.Abs(bottom - floor - AarisBattleRoyaleHouseGeometry.WindowSill) > .03f) continue; // Never authorize upper-floor drops.
                    Vector3 normal = localToWorld.MultiplyVector(opening.rotation * Vector3.forward).normalized;
                    if (Mathf.Abs(normal.y) > .001f || size.x < 1.2f || size.y < 2f)
                    { notes.Append("window " + i + " rejected: aperture; "); continue; }
                    if (Vector3.Dot(room - centre, normal) < 0f) normal = -normal;
                    Vector3 inside = centre + normal * 1.10f, outside = centre - normal * 1.10f;
                    inside.y = floor + .08f;
                    if (!PatchSupport(inside, floor, terrains, support, out float innerSupport) ||
                        Mathf.Abs(innerSupport - floor) > .025f ||
                        !TerrainPatch(outside, terrains, out float outerSupport) ||
                        Mathf.Abs(outerSupport - floor) > .25f)
                    { notes.Append("window " + i + " rejected: ground or launch floor; "); continue; }
                    outside.y = outerSupport + .08f;
                    if (!PatchSupport(outside, outerSupport, terrains, support, out float actualOuter) ||
                        Mathf.Abs(actualOuter - outerSupport) > .025f || capsule(inside, .31f, 1.8f) ||
                        capsule(outside, .31f, 1.8f) ||
                        !ArcClear(inside, outside, top, terrains, capsule) ||
                        !ArcClear(outside, inside, top, terrains, capsule))
                    { notes.Append("window " + i + " rejected: supported capsule trajectory; "); continue; }
                    // Prefer separate faces so two links do not merely duplicate adjacent windows.
                    bool sameFace = false;
                    for (int j = 0; j < accepted.Count; j++)
                    {
                        Vector3 previous = localToWorld.MultiplyVector(accepted[j].openingRotation * Vector3.forward).normalized;
                        if (Mathf.Abs(Vector3.Dot(previous, normal)) > .98f &&
                            Mathf.Abs(Vector3.Dot(localToWorld.MultiplyPoint3x4(accepted[j].openingCenter) - centre, normal)) < .2f)
                            sameFace = true;
                    }
                    if (sameFace) continue;
                    accepted.Add(new AarisArchitecturalTraversal.VaultLink {
                        insideFeet = inverse.MultiplyPoint3x4(inside), outsideFeet = inverse.MultiplyPoint3x4(outside),
                        openingCenter = opening.center, openingSize = opening.size, openingRotation = opening.rotation });
                    notes.Append("window " + i + " accepted bidirectionally; ");
                }
            }
            finally
            {
                if (temporary != null) Object.DestroyImmediate(temporary);
                if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview);
            }
            notes.Append("links=" + accepted.Count + "; ordinary doorway/stair routes retained; native vault QA still required.");
            report = notes.ToString();
            return accepted.ToArray();
        }

        private static bool PatchSupport(Vector3 point, float expected, Terrain[] terrains,
            SupportQuery support, out float centreHeight)
        {
            centreHeight = float.NegativeInfinity;
            for (int i = 0; i < 5; i++)
            {
                Vector3 sample = point + PatchOffset(i);
                sample.y = expected + .08f;
                float height = float.NegativeInfinity;
                if (SampleTerrain(sample, terrains, out float terrain) && Mathf.Abs(terrain - expected) <= .08f) height = terrain;
                if (support(sample, .08f, .18f, out float solid)) height = Mathf.Max(height, solid);
                if (!Finite(height) || Mathf.Abs(height - expected) > .08f) return false;
                if (i == 0) centreHeight = height;
            }
            return true;
        }

        private static bool TerrainPatch(Vector3 point, Terrain[] terrains, out float centre)
        {
            centre = 0f;
            if (!SampleTerrain(point, terrains, out centre)) return false;
            for (int i = 1; i < 5; i++)
                if (!SampleTerrain(point + PatchOffset(i), terrains, out float value) || Mathf.Abs(value - centre) > .075f) return false;
            return true;
        }

        private static bool ArcClear(Vector3 from, Vector3 to, float top, Terrain[] terrains, CapsuleQuery capsule)
        {
            if (!AarisArchitecturalTraversal.TryCreateVaultArc(from, to, top, out var arc)) return false;
            float elapsed = 0f;
            Vector3 previous = from;
            for (int step = 0; step < 80 && elapsed < arc.duration; step++)
            {
                float speed = Mathf.Sqrt(arc.horizontalVelocity.sqrMagnitude + arc.UpSpeedAt(elapsed) * arc.UpSpeedAt(elapsed));
                float dt = Mathf.Min(.015f, .10f / (speed + arc.gravity * .02f));
                float nextTime = Mathf.Min(arc.duration, elapsed + dt);
                Vector3 next = arc.FeetAt(nextTime);
                float pad = (next - previous).magnitude * .5f + arc.gravity * dt * dt * .125f + .001f;
                Vector3 middle = (previous + next) * .5f;
                if (capsule(middle - Vector3.up * pad, .31f + pad, 1.8f + 2f * pad)) return false;
                for (int i = 0; i < 5; i++)
                    if (!SampleTerrain(middle + PatchOffset(i), terrains, out float ground) ||
                        ground > Mathf.Min(previous.y, next.y) - pad + .015f) return false;
                elapsed = nextTime; previous = next;
            }
            return elapsed >= arc.duration;
        }

        private static Vector3 PatchOffset(int i) => i == 1 ? Vector3.right * .27f : i == 2 ? Vector3.left * .27f :
            i == 3 ? Vector3.forward * .27f : i == 4 ? Vector3.back * .27f : Vector3.zero;

        private static bool SampleTerrain(Vector3 position, Terrain[] terrains, out float height)
        {
            height = 0;
            for (int i = 0; i < terrains.Length; i++)
            {
                Terrain terrain = terrains[i]; if (terrain == null || terrain.terrainData == null) continue;
                TerrainData data = terrain.terrainData; Vector3 origin = terrain.transform.position, size = data.size;
                float x = (position.x - origin.x) / size.x, z = (position.z - origin.z) / size.z;
                if (x < 0 || x > 1 || z < 0 || z > 1 || data.GetInterpolatedNormal(x, z).y < .94f) continue;
                height = origin.y + data.GetInterpolatedHeight(x, z);
                return Finite(height) && height > -37.35f;
            }
            return false;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
#endif
