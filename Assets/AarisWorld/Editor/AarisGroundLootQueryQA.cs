#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Actual shared player/bot pickup ray. This temporary native fixture
    // checks saturated PhysX results without changing a real loot record.
    public static class AarisGroundLootQueryQA
    {
        public static void Run()
        {
            var report = new StringBuilder("Unity " + Application.unityVersion + " ground-loot query overflow\n");
            int exit = 0;
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                    throw new InvalidOperationException("EDITOR_BUSY");
                Verify(report);
                report.AppendLine("RESULT=PASS");
            }
            catch (Exception ex) { exit = 1; report.AppendLine("RESULT=FAIL " + ex); }
            string folder = Environment.GetEnvironmentVariable("AARIS_GAMEPLAY_QA_OUT");
            if (string.IsNullOrEmpty(folder)) folder = Path.Combine(Path.GetTempPath(), "aaris-ground-loot-query-qa");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "ground-loot-overflow.txt"), report.ToString());
            Debug.Log(report.ToString());
            if (Application.isBatchMode) EditorApplication.Exit(exit);
        }

        private static void Check(bool passed, string label, StringBuilder report)
        {
            report.AppendLine((passed ? "PASS " : "FAIL ") + label);
            if (!passed) throw new InvalidOperationException(label);
        }

        private static void Verify(StringBuilder report)
        {
            var root = new GameObject("Temporary native ground-loot overflow QA");
            try
            {
                var world = root.AddComponent<AarisWeaponLootWorld>(); world.enabled = false;
                var actor = new GameObject("Looter"); actor.transform.SetParent(root.transform, false);
                actor.transform.position = new Vector3(23000f, 8000f, 23000f);
                Vector3 pickup = actor.transform.position + Vector3.forward * 2f;
                Vector3 eye = actor.transform.position + Vector3.up * .95f;
                Vector3 delta = pickup + Vector3.up * .24f - eye;
                Ray ray = new Ray(eye, delta.normalized);
                var query = (Func<Transform, Vector3, bool>)Delegate.CreateDelegate(
                    typeof(Func<Transform, Vector3, bool>), world,
                    typeof(AarisWeaponLootWorld).GetMethod("HasClearPickupPath", BindingFlags.Instance | BindingFlags.NonPublic));
                Physics.SyncTransforms();
                Check(query(actor.transform, pickup), "Unobstructed native pickup path is clear", report);

                var barriers = new GameObject("Dense non-self blockers");
                barriers.transform.SetParent(root.transform, false);
                barriers.transform.position = actor.transform.position;
                var colliders = new BoxCollider[140];
                for (int i = 0; i < colliders.Length; i++)
                {
                    var node = new GameObject("Thin blocker", typeof(BoxCollider));
                    node.transform.SetParent(barriers.transform, false);
                    node.transform.localPosition = new Vector3(0f, 1f, .1f + i * .0125f);
                    colliders[i] = node.GetComponent<BoxCollider>();
                    colliders[i].size = new Vector3(1f, 2f, .004f);
                }
                Physics.SyncTransforms();
                var small = new RaycastHit[24]; var large = new RaycastHit[128];
                Check(Physics.RaycastNonAlloc(ray, small, delta.magnitude, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore) == small.Length &&
                    Physics.RaycastNonAlloc(ray, large, delta.magnitude, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore) == large.Length,
                    "Real blockers saturate both the 24-hit and 128-hit buffers", report);
                for (int i = 0; i < 8; i++) query(actor.transform, pickup);
                using var allocations = new AarisCombatSoakAllocationScope();
                allocations.Start();
                bool allBlocked = true;
                for (int i = 0; i < 100; i++) allBlocked &= !query(actor.transform, pickup);
                var blocked = allocations.Stop();
                report.AppendLine("MEASURE warmed100_dense_blocked_gc_alloc_events=" + blocked.events +
                    " bytes=" + (allocations.ByteCounterSupported ? blocked.bytes.ToString() : "UNAVAILABLE"));
                Check(allBlocked && blocked.events == 0 &&
                    (!allocations.ByteCounterSupported || blocked.bytes == 0),
                    "Known non-self blockers reject without overflow array allocation", report);

                // Preserve exactly the existing looter-child exclusion. A
                // full own-body result is not permission to reject or accept
                // early: the complete fallback must still inspect the lane.
                barriers.transform.SetParent(actor.transform, true);
                for (int i = 24; i < colliders.Length; i++) colliders[i].enabled = false;
                Physics.SyncTransforms();
                Check(Physics.RaycastNonAlloc(ray, small, delta.magnitude, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore) == small.Length && query(actor.transform, pickup),
                    "A full 24-hit all-self result remains a clear path", report);
                for (int i = 24; i < colliders.Length; i++) colliders[i].enabled = true;
                Physics.SyncTransforms();
                Check(Physics.RaycastNonAlloc(ray, large, delta.magnitude, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore) == large.Length,
                    "All-self fixture also fills the 128-hit overflow buffer", report);
                query(actor.transform, pickup);
                allocations.Start();
                bool selfOnlyClear = query(actor.transform, pickup);
                var complete = allocations.Stop();
                Check(selfOnlyClear && complete.events > 0,
                    "Full all-self overflow retains the complete allocating fallback", report);

                var hidden = new GameObject("Blocker beyond own colliders", typeof(BoxCollider));
                hidden.transform.SetParent(root.transform, false);
                hidden.transform.position = actor.transform.position + new Vector3(0f, 1f, 1.92f);
                hidden.GetComponent<BoxCollider>().size = new Vector3(1f, 2f, .02f);
                Physics.SyncTransforms();
                Check(!query(actor.transform, pickup),
                    "Self-collider saturation never conceals a real blocker", report);
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
#endif
