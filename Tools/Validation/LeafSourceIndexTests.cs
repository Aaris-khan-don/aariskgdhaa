using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Aaris.MapReview;
using UnityEngine;

internal static class LeafSourceIndexTests
{
    private static int assertions;
    private static void Require(bool condition, string name)
    {
        assertions++;
        if (!condition) throw new Exception(name);
    }

    private static byte[] Fixture(Vector3[] roots)
    {
        int left = roots.Min(r => AarisLeafSourceIndex.Cell(r.x));
        int bottom = roots.Min(r => AarisLeafSourceIndex.Cell(r.z));
        int width = roots.Max(r => AarisLeafSourceIndex.Cell(r.x)) - left + 1;
        int depth = roots.Max(r => AarisLeafSourceIndex.Cell(r.z)) - bottom + 1;
        Func<Vector3, int> key = root =>
            (AarisLeafSourceIndex.Cell(root.z) - bottom) * width + AarisLeafSourceIndex.Cell(root.x) - left;
        var ordered = roots.Select((root, tree) => new { root, tree })
            .OrderBy(entry => key(entry.root)).ThenBy(entry => entry.tree).ToArray();
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(AarisLeafSourceIndex.Signature);
            writer.Write((ushort)AarisLeafSourceIndex.Version); writer.Write((ushort)AarisLeafSourceIndex.CellSize);
            writer.Write(left); writer.Write(bottom); writer.Write((ushort)width); writer.Write((ushort)depth);
            writer.Write(roots.Length); writer.Write(roots.Length); writer.Write(AarisLeafSourceIndex.RecordSize);
            for (int i = 0; i < 32; i++) writer.Write((byte)(i + 1));
            int next = 0;
            for (int cell = 0; cell < width * depth; cell++)
            {
                writer.Write(next);
                while (next < ordered.Length && key(ordered[next].root) == cell) next++;
            }
            writer.Write(next);
            foreach (var source in ordered)
            {
                writer.Write(source.tree);
                writer.Write(source.root.x); writer.Write(source.root.y + 5f); writer.Write(source.root.z);
                writer.Write(source.root.x); writer.Write(source.root.y); writer.Write(source.root.z);
                writer.Write(0f); writer.Write(1f); writer.Write(0f); writer.Write(10f);
                writer.Write(0.1f); writer.Write(0.2f); writer.Write(0.1f); writer.Write(0.1f);
                writer.Write(0);
            }
            writer.Flush();
            return stream.ToArray();
        }
    }

    private static void Reject(byte[] good, int at, byte[] value, string name)
    {
        byte[] bad = (byte[])good.Clone();
        Array.Copy(value, 0, bad, at, value.Length);
        Require(AarisLeafSourceIndex.Read(new TextAsset(bad)) == null, name);
    }

    public static int Main()
    {
        try
        {
            Require(AarisLeafSourceIndex.Read(null) == null, "missing resource");
            Require(!AarisLeafSourceIndex.ValidateBytes(null), "missing bytes");
            Require(!AarisLeafSourceIndex.ValidateBytes(new byte[63]), "short header");
            byte[] valid = Fixture(new[] { new Vector3(-0.01f, 2f, 0f), new Vector3(0.01f, 3f, 0f) });
            AarisLeafSourceIndex index = AarisLeafSourceIndex.Read(new TextAsset(valid));
            Require(index != null && index.Count == 2 && index.TreeCount == 2, "valid negative-cell fixture");
            Require(index.AtlasSha256.StartsWith("01020304") && index.AtlasSha256.Length == 64, "atlas provenance");
            Require(!index.TryGet(-1, out _) && !index.TryGet(2, out _), "anchor range");
            Require(index.TryGet(0, out var source) && source.id == 0 && source.treeId == 0 &&
                source.root.x < 0 && source.position.y == 7f && source.height == 10f, "decoded source fields");
            var output = new AarisLeafSourceIndex.Source[64];
            Require(index.Query(new Vector3(0f, 900f, 0f), 1f, output) == 2, "query uses root XZ, not ear height");
            Require(output[0].id != output[1].id, "cross-cell uniqueness");
            Require(index.Query(new Vector3(99f, 0f, 99f), 1f, output) == 0, "outside map");
            Require(index.Query(new Vector3(0f, 0f, 0f), 33f, output) == 0, "oversize radius refused");
            Require(index.Query(new Vector3(0f, 0f, 0f), float.NaN, output) == 0, "NaN radius refused");
            Require(index.Query(new Vector3(float.PositiveInfinity, 0f, 0f), 1f, output) == 0, "nonfinite center refused");
            Require(index.Query(new Vector3(0f, 0f, 0f), 1f, null) == 0, "null output refused");
            Require(index.Query(new Vector3(0f, 0f, 0f), 1f, new AarisLeafSourceIndex.Source[1]) == 1, "caller capacity");

            int records = AarisLeafSourceIndex.HeaderSize + 4 * 3;
            Reject(valid, 0, BitConverter.GetBytes(0), "signature");
            Reject(valid, 4, BitConverter.GetBytes((ushort)99), "version");
            Reject(valid, 6, BitConverter.GetBytes((ushort)8), "cell scale");
            Reject(valid, 16, BitConverter.GetBytes((ushort)0), "zero width");
            Reject(valid, 20, BitConverter.GetBytes(-1), "negative count");
            Reject(valid, 24, BitConverter.GetBytes(3), "more trees than anchors");
            Reject(valid, 28, BitConverter.GetBytes(60), "record stride");
            Reject(valid, 32, new byte[32], "empty atlas provenance");
            Reject(valid, AarisLeafSourceIndex.HeaderSize, BitConverter.GetBytes(1), "offset starts at zero");
            Reject(valid, AarisLeafSourceIndex.HeaderSize + 4, BitConverter.GetBytes(3), "offset exceeds count");
            Reject(valid, AarisLeafSourceIndex.HeaderSize + 8, BitConverter.GetBytes(1), "missing final record");
            Reject(valid, records, BitConverter.GetBytes(-1), "negative tree id");
            Reject(valid, records, BitConverter.GetBytes(2), "tree id outside range");
            Reject(valid, records + 4, BitConverter.GetBytes(float.NaN), "nonfinite position");
            Reject(valid, records + 16, BitConverter.GetBytes(20f), "wrong spatial bucket");
            Reject(valid, records + 32, BitConverter.GetBytes(0f), "zero normal");
            Reject(valid, records + 40, BitConverter.GetBytes(float.PositiveInfinity), "nonfinite height");
            Reject(valid, records + 40, BitConverter.GetBytes(0f), "zero height");
            Reject(valid, records + 52, BitConverter.GetBytes(-0.1f), "negative UV width");
            Reject(valid, records + 44, BitConverter.GetBytes(0.99f), "UV exceeds atlas");
            Reject(valid, records + 60, BitConverter.GetBytes(1), "unknown record extension");
            Require(!AarisLeafSourceIndex.ValidateBytes(valid.Take(valid.Length - 1).ToArray()), "truncated record");
            Require(!AarisLeafSourceIndex.ValidateBytes(valid.Concat(new byte[1]).ToArray()), "trailing bytes");

            // Equal-distance anchors from different trees must remain in
            // stable ID order even when they straddle the capacity boundary.
            var ties = Enumerable.Range(0, 128).Select(i =>
                new Vector3((i % 4) + 1f, i, 1f)).ToArray();
            var tied = AarisLeafSourceIndex.Read(new TextAsset(Fixture(ties)));
            int[] expected = Enumerable.Range(0, ties.Length).OrderBy(i => ties[i].x).ToArray();
            foreach (int cap in new[] {1, 7, 32, 47, 64})
            {
                var limited = new AarisLeafSourceIndex.Source[cap];
                Require(tied.Query(new Vector3(0f, 0f, 0f), 12f, limited) == cap, "tie capacity");
                for (int i = 0; i < cap; i++)
                    Require(limited[i].id == expected[i], "truncated key order");
            }

            // Far groups fill the buffer before a nearer group displaces them.
            // Equal XZ may span distinct trees, and ties can cross a cell edge.
            // Keep each cell below its 256 / 3 sample quota for this exhaustive oracle.
            var grouped = new[] { 9f, 7f, 3f, 7f, -3f, 1f, 0f }
                .SelectMany((x, i) => Enumerable.Range(0, i == 2 ? 72 : i + 2)
                    .Select(y => new Vector3(x, y, i % 2 == 0 ? -1f : 1f))).ToArray();
            var groups = AarisLeafSourceIndex.Read(new TextAsset(Fixture(grouped)));
            foreach (float x in new[] { 0f, 2f, 8f })
            {
                var centerXZ = new Vector3(x, 0f, 0f);
                var ordered = Enumerable.Range(0, grouped.Length).Select(id =>
                {
                    Require(groups.TryGet(id, out var anchor), "read group member");
                    return anchor;
                }).OrderBy(a => Math.Abs(a.root.x - x)).ThenBy(a => a.id).ToArray();
                for (int cap = 1; cap <= 64; cap++)
                {
                    var limited = new AarisLeafSourceIndex.Source[cap];
                    Require(groups.Query(centerXZ, 12f, limited) == cap, "group capacity");
                    Require(limited.Select(a => a.id).SequenceEqual(ordered.Take(cap).Select(a => a.id)),
                        "stable ID order after partial group or tail displacement");
                }
            }

            // At 512 records the cell budget skips every second anchor.
            // A single root must not turn the phased sample into consecutive IDs.
            var packed = AarisLeafSourceIndex.Read(new TextAsset(Fixture(
                Enumerable.Repeat(new Vector3(4f, 0f, 0f), 512).ToArray())));
            Require(packed.Query(new Vector3(4f, 0f, 0f), 1f, output) == 64, "packed sample");
            for (int i = 0; i < 64; i++)
                Require(output[i].id == 2 * i + 1, "preserve sampled odd IDs across wrap");

            var roots = new Vector3[4096];
            for (int i = 0; i < roots.Length; i++) roots[i] = new Vector3((i % 64) * 0.24f, 0f, (i / 64) * 0.24f);
            byte[] dense = Fixture(roots);
            var reader = new AarisLeafSourceIndex.Reader(dense);
            int slices = 1;
            while (!reader.Step())
            {
                Require(reader.Result == null && ++slices <= 16, "partial index exposed or stalled");
            }
            Require(slices == 16 && reader.Result.Count == roots.Length, "dense cell must span 16 frames");
            reader = new AarisLeafSourceIndex.Reader(dense);
            slices = 1;
            while (!reader.Step(busy: true))
                Require(reader.Result == null && ++slices <= 64, "busy decode exposed or stalled");
            Require(slices == 64 && reader.Result.Count == roots.Length, "busy slice exceeded 64 anchors");
            byte[] corrupt = (byte[])dense.Clone();
            corrupt[corrupt.Length - 1] = 1;
            reader = new AarisLeafSourceIndex.Reader(corrupt);
            while (!reader.Step(busy: ++slices % 2 == 0))
                Require(reader.Result == null && slices <= 128, "corrupt index exposed early or stalled");
            Require(reader.Result == null, "late corruption ignored");
            index = AarisLeafSourceIndex.Read(new TextAsset(dense));
            Require(index != null, "dense cell accepted");
            var repeat = new AarisLeafSourceIndex.Source[64];
            Vector3 center = new Vector3(8f, 1f, 8f);
            int found = index.Query(center, 32f, output);
            Require(found == 64 && index.Query(center, 32f, repeat) == found, "dense result capacity and deterministic repeat");
            var ids = new HashSet<int>();
            float priorDistance = -1f;
            for (int i = 0; i < found; i++)
            {
                Require(ids.Add(output[i].id) && output[i].id == repeat[i].id, "dense unique stable IDs");
                float x = output[i].root.x - center.x, z = output[i].root.z - center.z;
                float distance = x * x + z * z;
                Require(distance >= priorDistance, "nearest ordering among bounded sample");
                priorDistance = distance;
                Require(index.TryGet(output[i].id, out source) && source.treeId == output[i].treeId,
                    "query IDs resolve exact source");
            }
            found = index.Query(center, 2f, output);
            for (int i = 0; i < found; i++)
            {
                float x = output[i].root.x - center.x, z = output[i].root.z - center.z;
                Require(x * x + z * z <= 4.00001f, "query radius containment");
            }
            Console.WriteLine("AARIS_LEAF_SOURCE_INDEX_PASS assertions=" + assertions);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
