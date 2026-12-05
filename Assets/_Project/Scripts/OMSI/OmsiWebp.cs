using System;
using System.Collections.Generic;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>Decodes RFC 9649 lossless WebP into top-down RGB, without platform image libraries.</summary>
    public static class OmsiWebp
    {
        // Bound allocations from untrusted tile responses: 64 MiB per ARGB image, 48 MiB per RGB image.
        // All VP8L coding features are supported within these resource limits.
        private const int MaximumPixels = 16 * 1024 * 1024;
        private const int MaximumPrefixGroups = 4096;
        private static readonly int[] CodeLengthOrder = { 17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
        // RFC 9649 section 3.6.2.2.1: (column offset, row offset), in distance-code order.
        private static readonly int[] DistanceMap =
        {
            0,1, 1,0, 1,1, -1,1, 0,2, 2,0, 1,2, -1,2, 2,1, -2,1,
            2,2, -2,2, 0,3, 3,0, 1,3, -1,3, 3,1, -3,1, 2,3, -2,3,
            3,2, -3,2, 0,4, 4,0, 1,4, -1,4, 4,1, -4,1, 3,3, -3,3,
            2,4, -2,4, 4,2, -4,2, 0,5, 3,4, -3,4, 4,3, -4,3, 5,0,
            1,5, -1,5, 5,1, -5,1, 2,5, -2,5, 5,2, -5,2, 4,4, -4,4,
            3,5, -3,5, 5,3, -5,3, 0,6, 6,0, 1,6, -1,6, 6,1, -6,1,
            2,6, -2,6, 6,2, -6,2, 4,5, -4,5, 5,4, -5,4, 3,6, -3,6,
            6,3, -6,3, 0,7, 7,0, 1,7, -1,7, 5,5, -5,5, 7,1, -7,1,
            4,6, -4,6, 6,4, -6,4, 2,7, -2,7, 7,2, -7,2, 3,7, -3,7,
            7,3, -7,3, 5,6, -5,6, 6,5, -6,5, 8,0, 4,7, -4,7, 7,4,
            -7,4, 8,1, 8,2, 6,6, -6,6, 8,3, 5,7, -5,7, 7,5, -7,5,
            8,4, 6,7, -6,7, 7,6, -7,6, 8,5, 7,7, -7,7, 8,6, 8,7
        };

        /// <summary>Recognizes a RIFF WEBP signature; DecodeRgb validates the complete container.</summary>
        public static bool IsWebp(byte[] bytes)
        {
            return bytes != null && bytes.Length >= 12 && FourCc(bytes, 0, "RIFF") && FourCc(bytes, 8, "WEBP");
        }

        public static OmsiRgbImage DecodeRgb(byte[] bytes)
        {
            if (!IsWebp(bytes) || ReadUInt(bytes, 4) != (uint)(bytes.Length - 8))
                throw Invalid("Invalid WebP RIFF header or size.");
            var payload = -1;
            var payloadSize = 0;
            var canvasWidth = 0;
            var canvasHeight = 0;
            for (var offset = 12; offset < bytes.Length;)
            {
                if (bytes.Length - offset < 8)
                    throw Invalid("Truncated WebP chunk header.");
                var size = ReadUInt(bytes, offset + 4);
                var end = (long)offset + 8 + size;
                var paddedEnd = end + (size & 1);
                if (paddedEnd > bytes.Length)
                    throw Invalid("Truncated WebP chunk.");
                var data = offset + 8;
                if ((size & 1) != 0 && bytes[(int)end] != 0)
                    throw Invalid("Invalid WebP chunk padding.");
                if (FourCc(bytes, offset, "VP8X"))
                {
                    if (offset != 12 || size != 10)
                        throw Invalid("Invalid WebP extended header.");
                    if ((bytes[data] & 2) != 0)
                        throw Invalid("Animated WebP is not supported for elevation tiles.");
                    canvasWidth = 1 + Read24(bytes, data + 4);
                    canvasHeight = 1 + Read24(bytes, data + 7);
                }
                else if (FourCc(bytes, offset, "VP8L"))
                {
                    if (payload >= 0 || size < 5)
                        throw Invalid("Invalid or duplicate WebP lossless chunk.");
                    payload = data;
                    payloadSize = (int)size;
                }
                else if (FourCc(bytes, offset, "VP8 "))
                    throw Invalid("Lossy WebP is not supported for elevation tiles; expected lossless VP8L.");
                else if (FourCc(bytes, offset, "ANIM") || FourCc(bytes, offset, "ANMF") || FourCc(bytes, offset, "ALPH"))
                    throw Invalid("Unsupported WebP animation or separate alpha chunk.");
                offset = (int)paddedEnd;
            }
            if (payload < 0 || bytes[payload] != 0x2f)
                throw Invalid("Expected a WebP lossless VP8L image.");
            var header = ReadUInt(bytes, payload + 1);
            if ((header >> 29) != 0)
                throw Invalid("Unsupported VP8L version.");
            var width = (int)(header & 0x3fff) + 1;
            var height = (int)((header >> 14) & 0x3fff) + 1;
            ValidateDimensions(width, height);
            if (canvasWidth != 0 && (canvasWidth != width || canvasHeight != height))
                throw Invalid("WebP canvas dimensions do not match the VP8L image.");
            var reader = new BitReader(bytes, payload + 5, payloadSize - 5);
            var transforms = new List<Transform>();
            var encodedWidth = width;
            var seen = 0;
            while (reader.Read(1) != 0)
            {
                var type = reader.Read(2);
                if ((seen & (1 << type)) != 0)
                    throw Invalid("Duplicate VP8L transform.");
                seen |= 1 << type;
                var transform = new Transform { Type = type, Width = encodedWidth };
                if (type == 0 || type == 1)
                {
                    transform.Bits = reader.Read(3) + 2;
                    transform.Data = DecodeImage(reader, Subsample(encodedWidth, transform.Bits), Subsample(height, transform.Bits), false);
                    if (type == 0)
                        foreach (var mode in transform.Data)
                            if (((mode >> 8) & 255) > 13)
                                throw Invalid("Invalid VP8L predictor mode.");
                }
                else if (type == 3)
                {
                    var count = reader.Read(8) + 1;
                    transform.Data = DecodeImage(reader, count, 1, false);
                    for (var i = 1; i < count; i++)
                        transform.Data[i] = Add(transform.Data[i], transform.Data[i - 1]);
                    transform.Bits = count <= 2 ? 3 : count <= 4 ? 2 : count <= 16 ? 1 : 0;
                    encodedWidth = Subsample(encodedWidth, transform.Bits);
                }
                transforms.Add(transform);
            }
            var pixels = DecodeImage(reader, encodedWidth, height, true);
            for (var i = transforms.Count - 1; i >= 0; i--)
                pixels = Inverse(pixels, height, transforms[i]);
            var rgb = new byte[width * height * 3];
            for (var i = 0; i < pixels.Length; i++)
            {
                rgb[i * 3] = (byte)(pixels[i] >> 16);
                rgb[i * 3 + 1] = (byte)(pixels[i] >> 8);
                rgb[i * 3 + 2] = (byte)pixels[i];
            }
            return new OmsiRgbImage(width, height, rgb);
        }

        private static uint[] DecodeImage(BitReader reader, int width, int height, bool topLevel)
        {
            ValidateDimensions(width, height);
            var hasCache = reader.Read(1) != 0;
            var cacheBits = hasCache ? reader.Read(4) : 0;
            if (cacheBits > 11 || (hasCache && cacheBits == 0))
                throw Invalid("Invalid VP8L color cache size.");
            var cache = cacheBits == 0 ? null : new uint[1 << cacheBits];
            uint[] meta = null;
            var metaBits = 0;
            var metaWidth = 0;
            var groupCount = 1;
            if (topLevel && reader.Read(1) != 0)
            {
                metaBits = reader.Read(3) + 2;
                metaWidth = Subsample(width, metaBits);
                meta = DecodeImage(reader, metaWidth, Subsample(height, metaBits), false);
                foreach (var pixel in meta)
                    groupCount = Math.Max(groupCount, (int)((pixel >> 8) & 0xffff) + 1);
            }
            if (groupCount > MaximumPrefixGroups)
                throw Invalid("VP8L prefix group count exceeds the decoder resource limit (4096).");
            var groups = new Huffman[groupCount][];
            for (var group = 0; group < groupCount; group++)
            {
                groups[group] = new[]
                {
                    ReadHuffman(reader, 280 + (cache == null ? 0 : cache.Length)),
                    ReadHuffman(reader, 256), ReadHuffman(reader, 256),
                    ReadHuffman(reader, 256), ReadHuffman(reader, 40)
                };
            }
            var pixels = new uint[width * height];
            var position = 0;
            while (position < pixels.Length)
            {
                var group = meta == null ? 0 : (int)((meta[((position / width) >> metaBits) * metaWidth + ((position % width) >> metaBits)] >> 8) & 0xffff);
                var trees = groups[group];
                var symbol = trees[0].Decode(reader);
                var count = 1;
                if (symbol < 256)
                {
                    var red = trees[1].Decode(reader);
                    var blue = trees[2].Decode(reader);
                    var alpha = trees[3].Decode(reader);
                    pixels[position] = ((uint)alpha << 24) | ((uint)red << 16) | ((uint)symbol << 8) | (uint)blue;
                }
                else if (symbol < 280)
                {
                    count = Prefix(reader, symbol - 256);
                    var distanceCode = Prefix(reader, trees[4].Decode(reader));
                    var distance = distanceCode > 120 ? distanceCode - 120 : Math.Max(1, DistanceMap[(distanceCode - 1) * 2] + DistanceMap[(distanceCode - 1) * 2 + 1] * width);
                    if (distance > position || count > pixels.Length - position)
                        throw Invalid("VP8L backward reference is outside the image.");
                    for (var i = 0; i < count; i++)
                        pixels[position + i] = pixels[position + i - distance];
                }
                else
                {
                    if (cache == null || symbol - 280 >= cache.Length)
                        throw Invalid("Invalid VP8L cache index.");
                    pixels[position] = cache[symbol - 280];
                }
                if (cache != null)
                    for (var i = 0; i < count; i++)
                    {
                        var pixel = pixels[position + i];
                        cache[unchecked(pixel * 0x1e35a7bdu) >> (32 - cacheBits)] = pixel;
                    }
                position += count;
            }
            return pixels;
        }

        private static Huffman ReadHuffman(BitReader reader, int alphabetSize)
        {
            var lengths = new int[alphabetSize];
            if (reader.Read(1) != 0)
            {
                var count = reader.Read(1) + 1;
                var first = reader.Read(reader.Read(1) == 0 ? 1 : 8);
                if (first >= alphabetSize)
                    throw Invalid("VP8L prefix symbol is outside its alphabet.");
                lengths[first] = 1;
                if (count == 2)
                {
                    var second = reader.Read(8);
                    if (second >= alphabetSize)
                        throw Invalid("VP8L prefix symbol is outside its alphabet.");
                    if (second == first)
                        throw Invalid("Duplicate symbol in VP8L simple prefix code.");
                    lengths[second] = 1;
                }
            }
            else
            {
                var count = reader.Read(4) + 4;
                var codeLengths = new int[19];
                for (var i = 0; i < count; i++)
                    codeLengths[CodeLengthOrder[i]] = reader.Read(3);
                var tree = new Huffman(codeLengths);
                var maxSymbols = alphabetSize;
                if (reader.Read(1) != 0)
                    maxSymbols = 2 + reader.Read(2 + 2 * reader.Read(3));
                if (maxSymbols > alphabetSize)
                    throw Invalid("Invalid VP8L prefix code length count.");
                var position = 0;
                var previous = 8;
                while (position < alphabetSize && maxSymbols-- > 0)
                {
                    var code = tree.Decode(reader);
                    if (code < 16)
                    {
                        lengths[position++] = code;
                        if (code != 0) previous = code;
                    }
                    else
                    {
                        var repeat = code == 16 ? 3 + reader.Read(2) : code == 17 ? 3 + reader.Read(3) : 11 + reader.Read(7);
                        if (repeat > alphabetSize - position)
                            throw Invalid("VP8L code length repetition exceeds its alphabet.");
                        var value = code == 16 ? previous : 0;
                        for (var i = 0; i < repeat; i++) lengths[position++] = value;
                    }
                }
            }
            return new Huffman(lengths);
        }

        private static int Prefix(BitReader reader, int code)
        {
            if (code < 4) return code + 1;
            var extra = (code - 2) >> 1;
            return ((2 + (code & 1)) << extra) + reader.Read(extra) + 1;
        }

        private static uint[] Inverse(uint[] pixels, int height, Transform transform)
        {
            var width = transform.Width;
            ValidateDimensions(width, height);
            if (transform.Type == 3)
            {
                var output = new uint[width * height];
                var packedWidth = Subsample(width, transform.Bits);
                var indexBits = 8 >> transform.Bits;
                var mask = (1 << indexBits) - 1;
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                    {
                        var packed = (int)(pixels[y * packedWidth + (x >> transform.Bits)] >> 8) & 255;
                        var index = (packed >> ((x & ((1 << transform.Bits) - 1)) * indexBits)) & mask;
                        output[y * width + x] = index < transform.Data.Length ? transform.Data[index] : 0;
                    }
                return output;
            }
            var blockWidth = Subsample(width, transform.Bits);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var position = y * width + x;
                    var pixel = pixels[position];
                    if (transform.Type == 0)
                    {
                        uint prediction;
                        if (y == 0) prediction = x == 0 ? 0xff000000u : pixels[position - 1];
                        else if (x == 0) prediction = pixels[position - width];
                        else
                        {
                            var mode = (int)((transform.Data[(y >> transform.Bits) * blockWidth + (x >> transform.Bits)] >> 8) & 255);
                            prediction = Predict(mode, pixels[position - 1], pixels[position - width], pixels[position - width - 1], pixels[position - width + 1]);
                        }
                        pixels[position] = Add(pixel, prediction);
                    }
                    else
                    {
                        var green = (int)((pixel >> 8) & 255);
                        var red = (int)((pixel >> 16) & 255);
                        var blue = (int)(pixel & 255);
                        if (transform.Type == 2)
                        {
                            red += green; blue += green;
                        }
                        else
                        {
                            var color = transform.Data[(y >> transform.Bits) * blockWidth + (x >> transform.Bits)];
                            red += Delta((int)color, green);
                            blue += Delta((int)(color >> 8), green) + Delta((int)(color >> 16), red & 255);
                        }
                        pixels[position] = (pixel & 0xff00ff00u) | ((uint)(red & 255) << 16) | (uint)(blue & 255);
                    }
                }
            return pixels;
        }

        private static uint Predict(int mode, uint left, uint top, uint topLeft, uint topRight)
        {
            switch (mode)
            {
                case 0: return 0xff000000u;
                case 1: return left;
                case 2: return top;
                case 3: return topRight;
                case 4: return topLeft;
                case 5: return Average(Average(left, topRight), top);
                case 6: return Average(left, topLeft);
                case 7: return Average(left, top);
                case 8: return Average(topLeft, top);
                case 9: return Average(top, topRight);
                case 10: return Average(Average(left, topLeft), Average(top, topRight));
                case 11:
                    var leftDistance = 0;
                    var topDistance = 0;
                    for (var shift = 0; shift < 32; shift += 8)
                    {
                        leftDistance += Math.Abs((int)((top >> shift) & 255) - (int)((topLeft >> shift) & 255));
                        topDistance += Math.Abs((int)((left >> shift) & 255) - (int)((topLeft >> shift) & 255));
                    }
                    return leftDistance < topDistance ? left : top;
                case 12: return ClampPredict(left, top, topLeft, false);
                case 13: return ClampPredict(Average(left, top), 0, topLeft, true);
                default: throw Invalid("Invalid VP8L predictor mode.");
            }
        }

        private static uint ClampPredict(uint a, uint b, uint c, bool half)
        {
            uint output = 0;
            for (var shift = 0; shift < 32; shift += 8)
            {
                var av = (int)((a >> shift) & 255);
                var bv = (int)((b >> shift) & 255);
                var cv = (int)((c >> shift) & 255);
                var value = half ? av + (av - cv) / 2 : av + bv - cv;
                output |= (uint)Math.Max(0, Math.Min(255, value)) << shift;
            }
            return output;
        }

        private static void ValidateDimensions(int width, int height)
        {
            if (width < 1 || height < 1 || (long)width * height > MaximumPixels)
                throw Invalid("VP8L image exceeds the decoder resource limit (16777216 pixels).");
        }

        private static uint Add(uint a, uint b)
        {
            return (((a & 0x00ff00ffu) + (b & 0x00ff00ffu)) & 0x00ff00ffu) |
                   (((a & 0xff00ff00u) + (b & 0xff00ff00u)) & 0xff00ff00u);
        }

        private static uint Average(uint a, uint b) { return (a & b) + (((a ^ b) & 0xfefefefeu) >> 1); }
        private static int Delta(int coefficient, int channel) { return (unchecked((sbyte)coefficient) * unchecked((sbyte)channel)) >> 5; }
        private static int Subsample(int size, int bits) { return (size + (1 << bits) - 1) >> bits; }
        private static InvalidDataException Invalid(string message) { return new InvalidDataException(message); }
        private static bool FourCc(byte[] bytes, int offset, string value)
        {
            return bytes[offset] == value[0] && bytes[offset + 1] == value[1] && bytes[offset + 2] == value[2] && bytes[offset + 3] == value[3];
        }
        private static uint ReadUInt(byte[] bytes, int offset)
        {
            return (uint)(bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24));
        }
        private static int Read24(byte[] bytes, int offset) { return bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16); }

        private sealed class Transform
        {
            public int Type;
            public int Width;
            public int Bits;
            public uint[] Data;
        }

        private sealed class BitReader
        {
            private readonly byte[] bytes;
            private readonly int end;
            private int offset;
            private ulong buffer;
            private int available;
            public BitReader(byte[] bytes, int offset, int length) { this.bytes = bytes; this.offset = offset; end = offset + length; }
            public long Remaining { get { return available + (long)(end - offset) * 8; } }
            public int Peek(int count)
            {
                if (count > Remaining) throw Invalid("Truncated VP8L bitstream.");
                while (available < count) { buffer |= (ulong)bytes[offset++] << available; available += 8; }
                return (int)(buffer & ((1UL << count) - 1));
            }
            public int Read(int count)
            {
                var value = Peek(count); buffer >>= count; available -= count; return value;
            }
        }

        private sealed class Huffman
        {
            private readonly int[] counts = new int[16];
            private readonly int[] firstCodes = new int[16];
            private readonly int[] firstSymbols = new int[16];
            private readonly int[] symbols;
            private readonly int[] fast;
            private readonly int single = -1;
            public Huffman(int[] lengths)
            {
                var total = 0;
                for (var i = 0; i < lengths.Length; i++)
                    if (lengths[i] != 0) { counts[lengths[i]]++; total++; single = i; }
                if (total == 0) throw Invalid("Empty VP8L prefix tree.");
                if (total == 1)
                {
                    if (lengths[single] != 1) throw Invalid("Invalid single-symbol VP8L prefix tree.");
                    return;
                }
                single = -1;
                var remaining = 1;
                var next = new int[16];
                var index = 0;
                for (var length = 1; length <= 15; length++)
                {
                    remaining = remaining * 2 - counts[length];
                    if (remaining < 0) throw Invalid("Oversubscribed VP8L prefix tree.");
                    firstCodes[length] = (firstCodes[length - 1] + counts[length - 1]) << 1;
                    firstSymbols[length] = index;
                    next[length] = index;
                    index += counts[length];
                }
                if (remaining != 0) throw Invalid("Incomplete VP8L prefix tree.");
                symbols = new int[total];
                fast = new int[256];
                var codes = (int[])firstCodes.Clone();
                for (var symbol = 0; symbol < lengths.Length; symbol++)
                {
                    var length = lengths[symbol];
                    if (length == 0) continue;
                    symbols[next[length]++] = symbol;
                    var code = codes[length]++;
                    if (length <= 8)
                    {
                        var reverse = 0;
                        for (var bit = 0; bit < length; bit++) reverse = (reverse << 1) | ((code >> bit) & 1);
                        for (var slot = reverse; slot < 256; slot += 1 << length) fast[slot] = (symbol << 4) | length;
                    }
                }
            }
            public int Decode(BitReader reader)
            {
                if (single >= 0) return single;
                if (reader.Remaining >= 8)
                {
                    var entry = fast[reader.Peek(8)];
                    if (entry != 0) { reader.Read(entry & 15); return entry >> 4; }
                }
                var code = 0;
                for (var length = 1; length <= 15; length++)
                {
                    code = (code << 1) | reader.Read(1);
                    var relative = code - firstCodes[length];
                    if (relative >= 0 && relative < counts[length]) return symbols[firstSymbols[length] + relative];
                }
                throw Invalid("Invalid VP8L prefix code.");
            }
        }
    }
}
