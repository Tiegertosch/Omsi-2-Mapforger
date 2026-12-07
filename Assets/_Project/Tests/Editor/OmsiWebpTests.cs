using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiWebpTests
    {
        [Test]
        public void LiteralPixelsAreDecodedInTopDownRgbOrder()
        {
            var bits = new Bits();
            bits.Put(0, 1); // No transforms.
            bits.Put(0, 1); // No cache.
            bits.Put(0, 1); // No meta prefix image.
            bits.Simple(10, 40);
            bits.Simple(128, 130);
            bits.Simple(20, 60);
            bits.Simple(255);
            bits.Simple(0);
            bits.Put(0, 3);
            bits.Put(7, 3);
            var bytes = Wrap(2, 1, bits.Bytes());
            Assert.IsTrue(OmsiWebp.IsWebp(bytes));
            var image = OmsiWebp.DecodeRgb(bytes);
            Assert.AreEqual(2, image.Width);
            Assert.AreEqual(1, image.Height);
            CollectionAssert.AreEqual(new byte[] { 128, 10, 20, 130, 40, 60 }, image.Rgb);
        }

        [Test]
        public void SubtractGreenWrapsEachChannelIndependently()
        {
            var bits = new Bits();
            bits.Put(1, 1);
            bits.Put(2, 2);
            bits.Put(0, 1);
            Solid(bits, 200, 100, 250, 255, true);
            CollectionAssert.AreEqual(new byte[] { 44, 100, 94 }, OmsiWebp.DecodeRgb(Wrap(1, 1, bits.Bytes())).Rgb);
        }

        [Test]
        public void InvalidContainersAndLossyImagesAreRejected()
        {
            Assert.IsFalse(OmsiWebp.IsWebp(null));
            Assert.IsFalse(OmsiWebp.IsWebp(new byte[12]));
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(null));
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(new byte[12]));
            var bytes = Wrap(1, 1, new byte[0]);
            bytes[12] = (byte)'V'; bytes[13] = (byte)'P'; bytes[14] = (byte)'8'; bytes[15] = (byte)' ';
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(bytes));
        }

        [Test]
        public void EveryTruncationOfAValidImageIsRejected()
        {
            var bits = new Bits(); bits.Put(0, 1); Solid(bits, 12, 34, 56, 255, true);
            var bytes = Wrap(1, 1, bits.Bytes());
            for (var length = 0; length < bytes.Length; length++)
            {
                var truncated = new byte[length]; Array.Copy(bytes, truncated, length);
                Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(truncated), "Length " + length);
            }
        }

        [Test]
        public void AllPredictorModesRespectBordersAndChannelArithmetic()
        {
            // Constant residuals make border propagation and right-edge TR wrapping observable.
            var expected = new[]
            {
                // Expected RGB was independently decoded from these streams with PIL/libwebp.
                "010203020406030609020406010203010203030609010203010203",
                "01020302040603060902040603060904080c03060904080c050a0f",
                "01020302040603060902040603060904080c03060904080c050a0f",
                "01020302040603060902040604080c03060903060904080c04080c",
                "010203020406030609020406020406030609030609030609030609",
                "01020302040603060902040603060903070b03060904080c04090d",
                "01020302040603060902040602050703060903060903070a03080b",
                "01020302040603060902040603060904080c03060904080c050a0f",
                "01020302040603060902040602050703070a03060903060903080b",
                "01020302040603060902040603070a03070a03060904090d04080c",
                "01020302040603060902040602060803070a03060903070b03080c",
                "01020302040603060902040603060904080c03060904080c050a0f",
                "01020302040603060902040604080c060c12030609060c1209121b",
                "01020302040603060902040603070a04090d03060904090d050c11"
            };
            for (var mode = 0; mode < 14; mode++)
            {
                var bits = new Bits(); bits.Put(1, 1); bits.Put(0, 2); bits.Put(0, 3);
                Solid(bits, 0, mode, 0, 255, false);
                bits.Put(0, 1); Solid(bits, 1, 2, 3, 0, true);
                var image = OmsiWebp.DecodeRgb(Wrap(3, 3, bits.Bytes()));
                CollectionAssert.AreEqual(Hex(expected[mode]), image.Rgb, "Predictor " + mode);
            }
        }

        [Test]
        public void SignedColorTransformUsesRestoredRedForBlue()
        {
            var bits = new Bits(); bits.Put(1, 1); bits.Put(1, 2); bits.Put(0, 3);
            Solid(bits, 224, 64, 240, 255, false); // red-to-blue=-32, green-to-blue=64, green-to-red=-16.
            bits.Put(0, 1); Solid(bits, 140, 200, 50, 255, true);
            CollectionAssert.AreEqual(new byte[] { 168, 200, 26 }, OmsiWebp.DecodeRgb(Wrap(1, 1, bits.Bytes())).Rgb);
        }

        [TestCase(2)]
        [TestCase(4)]
        [TestCase(16)]
        [TestCase(17)]
        [TestCase(256)]
        public void PaletteDeltasAndAllPackingWidthsAreDecoded(int count)
        {
            var bits = new Bits(); bits.Put(1, 1); bits.Put(3, 2); bits.Put(count - 1, 8);
            Solid(bits, 1, 2, 3, 1, false);
            bits.Put(0, 1);
            var index = count - 1;
            // A packed byte filled with the last palette index; width 9 checks row-tail handling.
            var packed = count == 2 ? 255 : count == 4 ? 255 : count == 16 ? 255 : index;
            Solid(bits, 0, packed, 0, 255, true);
            var expected = new byte[9 * 3];
            for (var i = 0; i < 9; i++) { expected[i * 3] = (byte)count; expected[i * 3 + 1] = (byte)(count * 2); expected[i * 3 + 2] = (byte)(count * 3); }
            CollectionAssert.AreEqual(expected, OmsiWebp.DecodeRgb(Wrap(9, 1, bits.Bytes())).Rgb);
        }

        [Test]
        public void OverlappingLzReferencesAndColorCacheProduceExactPixels()
        {
            var lz = new Bits(); lz.Put(0, 1); lz.Put(0, 1); lz.Put(0, 1);
            lz.TwoSymbols(280, 7, 261); // Literal then length 7..8.
            lz.Simple(11); lz.Simple(13); lz.Simple(255); lz.Simple(1); // Distance code 2 = previous pixel.
            lz.Put(0, 1); lz.Put(1, 1); lz.Put(0, 1);
            var expected = new byte[8 * 3];
            for (var i = 0; i < 8; i++) { expected[i * 3] = 11; expected[i * 3 + 1] = 7; expected[i * 3 + 2] = 13; }
            CollectionAssert.AreEqual(expected, OmsiWebp.DecodeRgb(Wrap(8, 1, lz.Bytes())).Rgb);
            var cache = new Bits(); cache.Put(0, 1); cache.Put(1, 1); cache.Put(3, 4); cache.Put(0, 1);
            var hash = (int)(unchecked(0xff0b070du * 0x1e35a7bdu) >> 29);
            cache.TwoSymbols(288, 7, 280 + hash);
            cache.Simple(11); cache.Simple(13); cache.Simple(255); cache.Simple(0);
            cache.Put(0, 1); cache.Put(1, 1);
            CollectionAssert.AreEqual(new byte[] { 11, 7, 13, 11, 7, 13 }, OmsiWebp.DecodeRgb(Wrap(2, 1, cache.Bytes())).Rgb);
        }

        [Test]
        public void MetaPrefixImageSelectsDifferentGroupsAtBlockBoundaries()
        {
            var bits = new Bits(); bits.Put(0, 1); bits.Put(0, 1); bits.Put(1, 1); bits.Put(0, 3);
            bits.Put(0, 1); bits.Simple(0, 1); bits.Simple(0); bits.Simple(0); bits.Simple(255); bits.Simple(0);
            bits.Put(0, 1); bits.Put(1, 1); // Two entropy-image pixels, groups 0 and 1.
            Group(bits, 10, 20, 30); Group(bits, 40, 50, 60);
            var expected = new byte[8 * 3];
            for (var i = 0; i < 8; i++) { expected[i * 3] = (byte)(i < 4 ? 10 : 40); expected[i * 3 + 1] = (byte)(i < 4 ? 20 : 50); expected[i * 3 + 2] = (byte)(i < 4 ? 30 : 60); }
            CollectionAssert.AreEqual(expected, OmsiWebp.DecodeRgb(Wrap(8, 1, bits.Bytes())).Rgb);
        }

        [Test]
        public void InvalidCacheSizesDuplicateTransformsAndBackReferencesAreRejected()
        {
            foreach (var size in new[] { 0, 12, 15 })
            {
                var bits = new Bits(); bits.Put(0, 1); bits.Put(1, 1); bits.Put(size, 4);
                Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(Wrap(1, 1, bits.Bytes())));
            }
            var duplicate = new Bits(); duplicate.Put(1, 1); duplicate.Put(2, 2); duplicate.Put(1, 1); duplicate.Put(2, 2);
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(Wrap(1, 1, duplicate.Bytes())));
            var lz = new Bits(); lz.Put(0, 1); lz.Put(0, 1); lz.Put(0, 1); lz.TwoSymbols(280, 7, 256);
            lz.Simple(0); lz.Simple(0); lz.Simple(255); lz.Simple(1); lz.Put(1, 1);
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(Wrap(1, 1, lz.Bytes())));
        }

        [Test]
        public void PredictorSubtractGreenAndLzAreAppliedInReverseTransformOrder()
        {
            var bits = new Bits();
            bits.Put(1, 1); bits.Put(2, 2); // Forward subtract-green.
            bits.Put(1, 1); bits.Put(0, 2); bits.Put(0, 3); Solid(bits, 0, 1, 0, 255, false);
            bits.Put(0, 1); bits.Put(0, 1); bits.Put(0, 1);
            bits.TwoSymbols(280, 2, 261);
            bits.Simple(1); bits.Simple(3); bits.Simple(0); bits.Simple(1);
            bits.Put(0, 1); bits.Put(1, 1); bits.Put(0, 1);
            var expected = new byte[24];
            for (var i = 0; i < 8; i++) { expected[i * 3] = (byte)(3 * (i + 1)); expected[i * 3 + 1] = (byte)(2 * (i + 1)); expected[i * 3 + 2] = (byte)(5 * (i + 1)); }
            CollectionAssert.AreEqual(expected, OmsiWebp.DecodeRgb(Wrap(8, 1, bits.Bytes())).Rgb);
        }

        [Test]
        public void ExtendedContainerSkipsOddMetadataAndChecksCanvasAndChunkPadding()
        {
            var bits = new Bits(); bits.Put(0, 1); Solid(bits, 12, 34, 56, 255, true);
            var plain = Wrap(1, 1, bits.Bytes());
            var extended = new byte[plain.Length + 28];
            Array.Copy(plain, 0, extended, 0, 12);
            Array.Copy(new byte[] { 86, 80, 56, 88, 10, 0, 0, 0 }, 0, extended, 12, 8);
            Array.Copy(new byte[] { 84, 69, 83, 84, 1, 0, 0, 0, 42, 0 }, 0, extended, 30, 10);
            Array.Copy(plain, 12, extended, 40, plain.Length - 12);
            SetSize(extended, extended.Length - 8);
            CollectionAssert.AreEqual(new byte[] { 12, 34, 56 }, OmsiWebp.DecodeRgb(extended).Rgb);
            extended[24] = 1;
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(extended));
            extended[24] = 0; extended[39] = 1;
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(extended));
            extended[39] = 0; extended[20] = 2;
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(extended));
        }

        [Test]
        public void TruncatedBitstreamsAndInvalidVersionAreRejectedWithValidRiffSizes()
        {
            var bits = new Bits(); bits.Put(0, 1); Solid(bits, 12, 34, 56, 255, true);
            var payload = bits.Bytes();
            for (var length = 0; length < payload.Length; length++)
            {
                var truncated = new byte[length]; Array.Copy(payload, truncated, length);
                Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(Wrap(1, 1, truncated)));
            }
            var bytes = Wrap(1, 1, payload); bytes[24] = 0x20;
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(bytes));
        }

        private static void SetSize(byte[] bytes, int size)
        {
            for (var i = 0; i < 4; i++) bytes[4 + i] = (byte)(size >> (8 * i));
        }

        private static void Group(Bits bits, int red, int green, int blue)
        {
            bits.Simple(green); bits.Simple(red); bits.Simple(blue); bits.Simple(255); bits.Simple(0);
        }

        private static byte[] Hex(string value)
        {
            var output = new byte[value.Length / 2];
            for (var i = 0; i < output.Length; i++) output[i] = Convert.ToByte(value.Substring(i * 2, 2), 16);
            return output;
        }

        // PIL/libwebp encoded these fixtures with lossless=True, quality=100, method=6.
        [TestCase("UklGRjAAAABXRUJQVlA4TCMAAAAvEoABAIWQBMmOcaT/wSyQTbhPm0kTkCTgnk72vP89sDI7CAA=", 19, 7, false)]
        [TestCase("UklGRjIAAABXRUJQVlA4TCUAAAAvJAAHAM1lRP9jV42oQ/8DSts2gvqi7r/04QNDP/4xAaCc3K8AAA==", 37, 29, true)]
        public void RealLibwebpFixturesPreserveEveryRgbByte(string encoded, int width, int height, bool gradient)
        {
            var image = OmsiWebp.DecodeRgb(Convert.FromBase64String(encoded));
            Assert.AreEqual(width, image.Width); Assert.AreEqual(height, image.Height);
            var expected = new byte[width * height * 3];
            var palette = new byte[] { 12, 45, 89, 250, 129, 2, 7, 9, 11 };
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var position = (y * width + x) * 3;
                    if (gradient)
                    {
                        expected[position] = (byte)(x * 7 + y * 3);
                        expected[position + 1] = (byte)(x * 5 + y * 11);
                        expected[position + 2] = (byte)(x * 9 + y * 17);
                    }
                    else Array.Copy(palette, ((x + y) % 3) * 3, expected, position, 3);
                }
            CollectionAssert.AreEqual(expected, image.Rgb);
        }

        [Test]
        public void DuplicateSymbolInSimpleTwoSymbolPrefixCodeIsRejected()
        {
            var bits = new Bits();
            bits.Put(0, 1); // No transforms
            bits.Put(0, 1); // No color cache
            bits.Put(0, 1); // No meta prefix codes
            bits.Put(1, 1); // Simple prefix code
            bits.Put(1, 1); // count == 2
            bits.Put(1, 1); // 8-bit first symbol
            bits.Put(42, 8); // first = 42
            bits.Put(42, 8); // second = 42 (duplicate)
            bits.Simple(12); bits.Simple(34); bits.Simple(255); bits.Simple(0); // Dummy simple codes for red, blue, alpha, distance
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(Wrap(1, 1, bits.Bytes())));
        }

        [Test]
        public void ExcessiveImageAndPrefixGroupAllocationsAreRejectedBeforeAllocation()
        {
            var bits = new Bits(); bits.Put(0, 1); Solid(bits, 12, 34, 56, 255, true);
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(Wrap(16384, 16384, bits.Bytes())));
            var groups = new Bits(); groups.Put(0, 1); groups.Put(0, 1); groups.Put(1, 1); groups.Put(0, 3);
            Solid(groups, 255, 255, 0, 255, false); // Entropy image requests group 65535.
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(Wrap(1, 1, groups.Bytes())));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CodeLengthRepeatsUseDefaultEightAndZeroRuns(bool longZeros)
        {
            var bits = new Bits(); bits.Put(0, 1); bits.Put(0, 1); bits.Put(0, 1);
            bits.Put(0, 1); bits.Put(5, 4); // Nine entries: 16 and either 17 or 18 form a two-leaf tree.
            for (var i = 0; i < 9; i++) bits.Put(i == (longZeros ? 1 : 0) || i == 8 ? 1 : 0, 3);
            bits.Put(0, 1);
            for (var i = 0; i < 42; i++) { bits.Put(0, 1); bits.Put(3, 2); } // 252 lengths of eight, including default previous length.
            bits.Put(0, 1); bits.Put(1, 2); // Four more lengths of eight.
            if (longZeros) { bits.Put(1, 1); bits.Put(13, 7); } // Code 18: 24 zeros.
            else for (var i = 0; i < 3; i++) { bits.Put(1, 1); bits.Put(5, 3); } // Code 17: three runs of eight zeros.
            bits.Simple(12); bits.Simple(34); bits.Simple(255); bits.Simple(0);
            bits.Put(0xac, 8); // Canonical green symbol 0x35, in bitstream order.
            CollectionAssert.AreEqual(new byte[] { 12, 53, 34 }, OmsiWebp.DecodeRgb(Wrap(1, 1, bits.Bytes())).Rgb);
        }

        [Test]
        public void RealLibwebpAlphaFixturePreservesPredictionAndCacheState()
        {
            var image = OmsiWebp.DecodeRgb(Convert.FromBase64String("UklGRoAAAABXRUJQVlA4THQAAAAvFgAEELkyRPQ/BgratmHKH/TZH4T6R/8ngKh/YNC2jSATOP6Ef9n0CGaBcRtJinPr5eMvg+K2bdwYk2vvfhNACM3jx4AlBj58ruYNKs5RXCAwj+ov0HCPckJiHfUrBgUdb6IAXiUyYQcQULAHNjwgRX4AAA=="));
            Assert.AreEqual(23, image.Width); Assert.AreEqual(17, image.Height);
            // Expected bytes come from libwebp decoding; RGB under fully transparent pixels is encoder-defined.
            using (var hash = System.Security.Cryptography.SHA256.Create())
                Assert.AreEqual("8c73d117a15edf93e0122654a6877c05dd5457d9513ab57684fa4c7865e8249e", BitConverter.ToString(hash.ComputeHash(image.Rgb)).Replace("-", "").ToLowerInvariant());
        }

        private static void Solid(Bits bits, int red, int green, int blue, int alpha, bool topLevel)
        {
            bits.Put(0, 1);
            if (topLevel) bits.Put(0, 1);
            bits.Simple(green); bits.Simple(red); bits.Simple(blue); bits.Simple(alpha); bits.Simple(0);
        }

        private static byte[] Wrap(int width, int height, byte[] payload)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new byte[] { 82, 73, 70, 70 });
                var size = 5 + payload.Length;
                writer.Write((uint)(12 + size + (size & 1)));
                writer.Write(new byte[] { 87, 69, 66, 80, 86, 80, 56, 76 });
                writer.Write((uint)size);
                writer.Write((byte)0x2f);
                writer.Write((uint)((width - 1) | ((height - 1) << 14)));
                writer.Write(payload);
                if ((size & 1) != 0) writer.Write((byte)0);
                return stream.ToArray();
            }
        }

        private sealed class Bits
        {
            private readonly List<byte> bytes = new List<byte>();
            private int position;
            public void Put(int value, int count)
            {
                for (var bit = 0; bit < count; bit++, position++)
                {
                    if ((position & 7) == 0) bytes.Add(0);
                    if (((value >> bit) & 1) != 0) bytes[position >> 3] |= (byte)(1 << (position & 7));
                }
            }
            public void Simple(int first, int second = -1)
            {
                Put(1, 1); Put(second < 0 ? 0 : 1, 1); Put(1, 1); Put(first, 8);
                if (second >= 0) Put(second, 8);
            }
            public void TwoSymbols(int alphabetSize, int first, int second)
            {
                Put(0, 1); Put(0, 4); // Normal lengths; the length alphabet contains only 0 and 1.
                Put(0, 3); Put(0, 3); Put(1, 3); Put(1, 3);
                Put(0, 1);
                for (var i = 0; i < alphabetSize; i++) Put(i == first || i == second ? 1 : 0, 1);
            }
            public byte[] Bytes() { return bytes.ToArray(); }
        }
    }
}
