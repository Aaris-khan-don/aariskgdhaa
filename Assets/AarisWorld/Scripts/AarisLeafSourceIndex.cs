using System;
using UnityEngine;

namespace Aaris.MapReview
{
    // Read-only, offline-baked native leaf locations. The sound-emitter index
    // deliberately remains separate: a canopy audio position is not a leaf.
    public sealed class AarisLeafSourceIndex
    {
        public const int Signature = 0x314c5241; // ARL1
        public const int Version = 1;
        public const int CellSize = 16;
        public const int HeaderSize = 64; // Includes the paired atlas PNG SHA-256.
        public const int RecordSize = 64;
        public const int MaximumAnchors = 65536;
        public const int MaximumTrees = 16384;
        public const int MaximumCells = 65536;
        internal const int MaximumQueryResults = 64;
        private const int MaximumQueryRecords = 256;

        internal struct Source
        {
            internal int id, treeId;
            internal Vector3 position, root, normal;
            internal float height;
            internal Vector4 uvRect;
        }

        private readonly byte[] bytes;
        private readonly int originX, originZ, width, depth, records;
        public int Count { get; }
        public int TreeCount { get; }
        public string AtlasSha256 => BitConverter.ToString(bytes, 32, 32).Replace("-", "").ToLowerInvariant();

        private AarisLeafSourceIndex(byte[] data, int x, int z, int width, int depth,
            int count, int trees)
        {
            bytes = data;
            originX = x;
            originZ = z;
            this.width = width;
            this.depth = depth;
            Count = count;
            TreeCount = trees;
            records = HeaderSize + 4 * (width * depth + 1);
        }

        public static int Cell(float metres) => Mathf.FloorToInt(metres / CellSize);

        public static AarisLeafSourceIndex Read(TextAsset asset)
        {
            if (asset == null || !BitConverter.IsLittleEndian) return null;
            return Parse(asset.bytes);
        }

        // Editor preflight validates bytes before either generated asset is
        // replaced. Runtime callers use Read so the retained byte[] is owned.
        public static bool ValidateBytes(byte[] data) => Parse(data) != null;

        private static AarisLeafSourceIndex Parse(byte[] data)
        {
            var reader = new Reader(data);
            while (!reader.Step()) { }
            return reader.Result;
        }

        private static AarisLeafSourceIndex ReadHeader(byte[] data)
        {
            if (data == null || !BitConverter.IsLittleEndian) return null;
            if (data.Length < HeaderSize || BitConverter.ToInt32(data, 0) != Signature ||
                BitConverter.ToUInt16(data, 4) != Version ||
                BitConverter.ToUInt16(data, 6) != CellSize ||
                BitConverter.ToInt32(data, 28) != RecordSize)
                return null;
            bool hasAtlasHash = false;
            for (int i = 32; i < HeaderSize; i++) hasAtlasHash |= data[i] != 0;
            if (!hasAtlasHash) return null;

            int x = BitConverter.ToInt32(data, 8), z = BitConverter.ToInt32(data, 12);
            int w = BitConverter.ToUInt16(data, 16), d = BitConverter.ToUInt16(data, 18);
            int count = BitConverter.ToInt32(data, 20), trees = BitConverter.ToInt32(data, 24);
            long cells = (long)w * d;
            if (x < -65536 || x > 65536 || z < -65536 || z > 65536 ||
                w == 0 || d == 0 || cells > MaximumCells ||
                count <= 0 || count > MaximumAnchors || trees <= 0 || trees > MaximumTrees ||
                trees > count || data.LongLength != HeaderSize + 4 * (cells + 1) + (long)RecordSize * count)
                return null;

            var index = new AarisLeafSourceIndex(data, x, z, w, d, count, trees);
            return index.Offset(0) == 0 ? index : null;
        }

        // The entire spatial table has to be valid before any query is safe.
        // Count both empty cells and records, including a single very dense cell.
        internal sealed class Reader
        {
            private AarisLeafSourceIndex pending;
            private int cell, record;
            internal AarisLeafSourceIndex Result { get; private set; }

            internal Reader(byte[] data) => pending = ReadHeader(data);

            internal bool Step(bool busy = false)
            {
                var index = pending;
                if (index == null) return true;
                int cells = index.width * index.depth;
                // Keep making progress during native streaming without a full
                // decode slice on top of a model or district integration.
                int cellsLeft = busy ? 192 : 768, recordsLeft = busy ? 64 : 256;
                while (cell < cells && cellsLeft-- > 0)
                {
                    int end = index.Offset(cell + 1);
                    if (end < record || end > index.Count) { pending = null; return true; }
                    while (record < end)
                    {
                        if (recordsLeft-- == 0) return false;
                        Source source = index.Decode(record);
                        if (!Valid(source, index.TreeCount) ||
                            Cell(source.root.x) - index.originX != cell % index.width ||
                            Cell(source.root.z) - index.originZ != cell / index.width ||
                            BitConverter.ToInt32(index.bytes, index.records + record * RecordSize + 60) != 0)
                        {
                            pending = null;
                            return true;
                        }
                        record++;
                    }
                    cell++;
                }
                if (cell != cells) return false;
                if (record == index.Count) Result = index;
                pending = null;
                return true;
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);

        private static bool Valid(Source s, int trees)
        {
            if ((uint)s.treeId >= (uint)trees || !Finite(s.position) || !Finite(s.root) ||
                !Finite(s.normal) || !Finite(s.height) || s.height < 0.25f || s.height > 200f ||
                Mathf.Abs(s.root.x) > 1000000f || Mathf.Abs(s.root.y) > 100000f ||
                Mathf.Abs(s.root.z) > 1000000f ||
                (s.position - s.root).sqrMagnitude > s.height * s.height * 4f)
                return false;
            float normalLength = s.normal.sqrMagnitude;
            if (normalLength < 0.98f || normalLength > 1.02f) return false;
            Vector4 uv = s.uvRect;
            return Finite(uv.x) && Finite(uv.y) && Finite(uv.z) && Finite(uv.w) &&
                uv.x >= 0f && uv.y >= 0f && uv.z > 0f && uv.w > 0f &&
                uv.x + uv.z <= 1.00001f && uv.y + uv.w <= 1.00001f;
        }

        private int Offset(int cell) => BitConverter.ToInt32(bytes, HeaderSize + cell * 4);
        private float Float(int offset) => BitConverter.ToSingle(bytes, offset);
        private Vector3 Vector(int offset) => new Vector3(Float(offset), Float(offset + 4), Float(offset + 8));

        private Source Decode(int id)
        {
            int p = records + id * RecordSize;
            return new Source
            {
                id = id, treeId = BitConverter.ToInt32(bytes, p),
                position = Vector(p + 4), root = Vector(p + 16), normal = Vector(p + 28),
                height = Float(p + 40),
                uvRect = new Vector4(Float(p + 44), Float(p + 48), Float(p + 52), Float(p + 56))
            };
        }

        internal bool TryGet(int anchorId, out Source source)
        {
            if ((uint)anchorId >= (uint)Count)
            {
                source = default;
                return false;
            }
            source = Decode(anchorId);
            return true;
        }

        // Query budgets include rejected candidates. A dense cell is sampled
        // across its full range rather than always using its first trees.
        // This is a cosmetic bounded selection, not an exhaustive nearest query.
        internal int Query(Vector3 center, float radius, Source[] output)
        {
            if (output == null || output.Length == 0 || !Finite(center) || !Finite(radius) ||
                radius <= 0f || radius > 32f || Mathf.Abs(center.x) > 1000000f || Mathf.Abs(center.z) > 1000000f)
                return 0;
            int left = Mathf.Max(0, Cell(center.x - radius) - originX);
            int right = Mathf.Min(width - 1, Cell(center.x + radius) - originX);
            int bottom = Mathf.Max(0, Cell(center.z - radius) - originZ);
            int top = Mathf.Min(depth - 1, Cell(center.z + radius) - originZ);
            if (left > right || bottom > top) return 0;

            // Adjacent cells share an endpoint. Read each offset once per
            // row and reuse it after the populated-cell count sets the budget.
            // The 32 m radius cap bounds this scratch to a few 16 m cells.
            int stride = right - left + 2;
            Span<int> offsets = stackalloc int[stride * (top - bottom + 1)];
            int populated = 0, cursor = 0;
            for (int z = bottom; z <= top; z++)
            {
                int first = Offset(z * width + left);
                offsets[cursor++] = first;
                for (int x = left; x <= right; x++)
                {
                    int end = Offset(z * width + x + 1);
                    offsets[cursor++] = end;
                    if (end != first) populated++;
                    first = end;
                }
            }
            if (populated == 0) return 0;
            int checksPerCell = Mathf.Max(1, MaximumQueryRecords / populated);
            int capacity = Mathf.Min(output.Length, MaximumQueryResults);
            float radiusSq = radius * radius;
            // Rank compact keys first. Only the retained anchors need normals,
            // UV rectangles and full positions. Scratch is local even if a
            // second reader queries the same immutable index.
            Span<int> ids = stackalloc int[MaximumQueryResults];
            Span<float> scores = stackalloc float[MaximumQueryResults];
            int found = 0;
            for (int z = bottom; z <= top; z++)
                for (int x = left; x <= right; x++)
                {
                    int at = (z - bottom) * stride + (x - left);
                    int first = offsets[at], length = offsets[at + 1] - first;
                    if (length == 0) continue;
                    int cell = z * width + x;
                    int checks = Mathf.Min(length, checksPerCell);
                    // A stable spatial phase varies which dense-cell anchors
                    // are admitted as the listener moves without a frame RNG.
                    uint phase = checks == length ? 0u : unchecked((uint)(Mathf.FloorToInt(center.x * 0.25f) * 1597) ^
                        (uint)(Mathf.FloorToInt(center.z * 0.25f) * 3571) ^ (uint)cell);
                    for (int n = 0; n < checks; n++)
                    {
                        int relative = checks == length ? n : (int)(((long)n * length / checks + phase % (uint)length) % length);
                        int id = first + relative;
                        int root = records + id * RecordSize + 16;
                        float rootX = Float(root), rootZ = Float(root + 8);
                        float dx = rootX - center.x, dz = rootZ - center.z;
                        float score = dx * dx + dz * dz;
                        if (score > radiusSq || (found == capacity && score > scores[found - 1])) continue;
                        int insert = 0, end = found;
                        while (insert < end)
                        {
                            int mid = (insert + end) >> 1;
                            if (scores[mid] < score || (scores[mid] == score && ids[mid] < id))
                                insert = mid + 1;
                            else end = mid;
                        }
                        if (insert >= capacity) continue;
                        // The bake places several anchors of one tree together.
                        // Consecutive IDs at identical XZ rank as a single run.
                        // A thinned cell can skip or wrap IDs, so keep it scalar.
                        int run = 1;
                        if (checks == length)
                        {
                            while (n + run < checks)
                            {
                                int next = root + run * RecordSize;
                                if (Float(next) != rootX || Float(next + 8) != rootZ) break;
                                run++;
                            }
                            n += run - 1;
                        }
                        int take = Mathf.Min(run, capacity - insert);
                        found = Mathf.Min(found + take, capacity);
                        for (int i = found - 1; i >= insert + take; i--)
                        {
                            ids[i] = ids[i - take];
                            scores[i] = scores[i - take];
                        }
                        for (int i = 0; i < take; i++)
                        {
                            ids[insert + i] = id + i;
                            scores[insert + i] = score;
                        }
                    }
                }
            for (int i = 0; i < found; i++) output[i] = Decode(ids[i]);
            return found;
        }
    }
}
