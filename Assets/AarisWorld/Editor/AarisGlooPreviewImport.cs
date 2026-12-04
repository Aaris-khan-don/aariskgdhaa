using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Aaris.MapReview.Editor
{
    public sealed class AarisGlooPreviewImport : AssetPostprocessor
    {
        private void OnPostprocessModel(GameObject model)
        {
            if (assetPath != "Assets/Resources/AarisCombat/GlooWall.obj") return;
            int index = 0;
            foreach (var filter in model.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh source = filter.sharedMesh;
                if (source == null || source.subMeshCount < 2 ||
                    !filter.TryGetComponent<MeshRenderer>(out _)) continue;

                var indices = new List<int>();
                var part = new List<int>();
                for (int slot = 0; slot < source.subMeshCount; slot++)
                {
                    if (source.GetTopology(slot) != MeshTopology.Triangles)
                    {
                        indices.Clear();
                        break;
                    }
                    source.GetTriangles(part, slot, true);
                    indices.AddRange(part);
                }
                if (indices.Count == 0) continue;

                // Only the preview shares one finish across every triangle.
                // Keep triangle order for alpha blending, and preserve imported
                // vertex attributes, hard normals and UV seams exactly.
                Mesh preview = Object.Instantiate(source);
                preview.name = source.name + " placement preview";
                preview.subMeshCount = 1;
                preview.SetTriangles(indices, 0, false);
                preview.bounds = source.bounds;
                context.AddObjectToAsset("GlooPreview" + index++, preview);
                filter.gameObject.AddComponent<AarisGlooPreviewGeometry>().mesh = preview;
            }
        }
    }
}
