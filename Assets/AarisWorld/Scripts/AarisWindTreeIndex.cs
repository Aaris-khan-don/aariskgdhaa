using System;
using UnityEngine;

namespace Aaris.MapReview
{
    // Baked from native TerrainData by AarisWindTreeIndexBaker. One 16 m cell
    // and its neighbours cover the complete 12 m radius, including tile seams.
    public sealed class AarisWindTreeIndex
    {
        private const int CellSize = 16;
        public const int Signature = 0x31575241; // ARW1
        internal const int HeaderSize = 14;
        internal const int RecordSize = 12;

        private const float InverseRangeSquared = 1f / (12f * 12f);
        private readonly byte[] data;
        private readonly int originX, originZ, width, depth, records;

        private AarisWindTreeIndex(byte[] data, int x, int z, int width, int depth)
        {
            this.data = data;
            originX = x;
            originZ = z;
            this.width = width;
            this.depth = depth;
            records = HeaderSize + 2 * (width * depth + 1);
        }

        public static int Cell(float worldMetres) => Mathf.FloorToInt(worldMetres / CellSize);

        public static AarisWindTreeIndex Read(TextAsset asset)
        {
            if (asset == null) return null;
            byte[] data = asset.bytes;
            if (!BitConverter.IsLittleEndian || data.Length < HeaderSize ||
                BitConverter.ToInt32(data, 0) != Signature)
                return null;

            int width = BitConverter.ToUInt16(data, 8);
            int depth = BitConverter.ToUInt16(data, 10);
            int count = BitConverter.ToUInt16(data, 12);
            long cells = (long)width * depth;
            if (width == 0 || depth == 0 || count == 0 ||
                data.Length != HeaderSize + 2 * (cells + 1) + RecordSize * count)
                return null;

            var index = new AarisWindTreeIndex(data, BitConverter.ToInt16(data, 4),
                BitConverter.ToInt16(data, 6), width, depth);
            int previous = index.Offset(0);
            if (previous != 0) return null;
            for (int i = 1; i <= cells; i++)
            {
                int next = index.Offset(i);
                if (next < previous || next > count) return null;
                previous = next;
            }
            return previous == count ? index : null;
        }

        private int Offset(int cell)
        {
            // Read already verified the little-endian layout and table length.
            // Decode in place during the full validation pass and row queries.
            int at = HeaderSize + 2 * cell;
            return data[at] | (data[at + 1] << 8);
        }

        internal float Sample(AarisLandscapeWind wind, Vector3 ear, out Vector3 emitter)
        {
            emitter = ear;
            if (!wind.IsBlowing) return 0f;
            int cellX = Cell(ear.x) - originX;
            int cellZ = Cell(ear.z) - originZ;
            int endX = Mathf.Min(cellX + 1, width - 1);
            int endZ = Mathf.Min(cellZ + 1, depth - 1);
            int startX = Mathf.Max(cellX - 1, 0);
            if (startX > endX) return 0f;
            float sum = 0f, loudest = 0f;
            Vector3 weightedPosition = Vector3.zero;

            for (int z = Mathf.Max(cellZ - 1, 0); z <= endZ; z++)
            {
                // The three adjacent X cells form a single contiguous span.
                int row = z * width;
                int end = Offset(row + endX + 1);
                for (int i = Offset(row + startX); i < end; i++)
                {
                    int record = records + RecordSize * i;
                    float x = BitConverter.ToSingle(data, record);
                    float zWorld = BitConverter.ToSingle(data, record + 4);
                    float y = BitConverter.ToInt16(data, record + 8) * (1f / 16f);
                    y += data[record + 10] * (1f / 16f);
                    var position = new Vector3(x, y, zWorld);
                    Vector3 d = position - ear;
                    float distanceSquared = d.x * d.x + d.z * d.z + 0.45f * d.y * d.y;
                    float weight = 1f - distanceSquared * InverseRangeSquared;
                    if (weight <= 0f) continue;

                    // Use the actual tree pivot X/Z here, exactly as in the
                    // SpeedTree vertex shader. Only attenuation uses height.
                    float gust = wind.Sample(position);
                    float spread = data[record + 11] * (1f / 255f);
                    float energy = Mathf.Min(wind.Strength, 1.35f) * (.26f + .74f * gust);
                    float voice = energy * weight * weight * spread;
                    weightedPosition += position * voice;
                    sum += voice;
                    loudest = Mathf.Max(loudest, voice);
                }
            }
            if (sum <= 0.0001f) return 0f;
            emitter = weightedPosition / sum;
            // A group gains only a small amount over its loudest tree. All
            // weights are continuous when the listener crosses a cell edge.
            return Mathf.Clamp01(loudest + (sum - loudest) * 0.28f);
        }
    }
}
