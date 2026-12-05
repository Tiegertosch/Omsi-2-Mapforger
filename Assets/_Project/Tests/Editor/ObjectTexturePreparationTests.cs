using System;
using NUnit.Framework;
using OmsiMapEditor.OMSI;
using OmsiMapEditor.World;

namespace OmsiMapEditor.Tests
{
    public sealed class ObjectTexturePreparationTests
    {
        private const string TwoRows = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAACCAYAAACZgbYnAAAAEklEQVR4nGP4z8Dwn4GB4b8DABE5Az51PEohAAAAAElFTkSuQmCC";

        [Test]
        public void DecodesPngInFileRowOrderAndPreservesAlpha()
        {
            var reserved = 0;
            var image = ObjectTexturePreparation.TryDecode(Convert.FromBase64String(TwoRows), bytes => { reserved += bytes; return true; }, bytes => reserved -= bytes);

            Assert.That(image, Is.Not.Null);
            Assert.That(image.Width, Is.EqualTo(1));
            Assert.That(image.Height, Is.EqualTo(2));
            Assert.That(reserved, Is.EqualTo(8));
            CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 255, 0, 0, 255, 64 }, image.Data);
        }

        [Test]
        public void DecodesJpegAsRgbInFileRowOrder()
        {
            const string jpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAQAAgDAREAAhEBAxEB/8QAFAABAAAAAAAAAAAAAAAAAAAACP/EABQQAQAAAAAAAAAAAAAAAAAAAAD/xAAWAQEBAQAAAAAAAAAAAAAAAAAKCAn/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwAXpTb+CGVQNe//2Q==";
            var reserved = 0;
            var image = ObjectTexturePreparation.TryDecode(Convert.FromBase64String(jpeg), bytes => { reserved += bytes; return true; }, _ => Assert.Fail("Valid JPEG released its reservation."));

            Assert.That(image, Is.Not.Null);
            Assert.That(image.Width, Is.EqualTo(8));
            Assert.That(image.Height, Is.EqualTo(16));
            Assert.That(reserved, Is.EqualTo(8 * 16 * 3));
            Assert.That(image.Data[0], Is.GreaterThan(240));
            Assert.That(image.Data[2], Is.LessThan(15));
            Assert.That(image.Data[8 * 8 * 3], Is.LessThan(15));
            Assert.That(image.Data[8 * 8 * 3 + 2], Is.GreaterThan(240));
        }

        [Test]
        public void DeclinedReservationUsesFallbackWithoutReleasingUnreservedBytes()
        {
            var requested = 0;
            var image = ObjectTexturePreparation.TryDecode(Convert.FromBase64String(TwoRows), bytes => { requested = bytes; return false; }, _ => Assert.Fail("No reservation to release."));

            Assert.That(requested, Is.EqualTo(8));
            Assert.That(image, Is.Null);
        }

        [Test]
        public void BrokenPngReleasesPixelsReservedFromItsHeader()
        {
            var encoded = Convert.FromBase64String(TwoRows);
            encoded[41] = 0; // Invalid zlib header inside IDAT; IHDR remains readable.
            var requested = 0;
            var released = 0;
            var image = ObjectTexturePreparation.TryDecode(encoded, bytes => { requested += bytes; return true; }, bytes => released += bytes);

            Assert.That(image, Is.Null);
            Assert.That(requested, Is.EqualTo(8));
            Assert.That(released, Is.EqualTo(requested));
        }

        [Test]
        public void DownscalesLargeImageToMaximumEdgeAndReservesReducedBytes()
        {
            const string jpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAQAAgDAREAAhEBAxEB/8QAFAABAAAAAAAAAAAAAAAAAAAACP/EABQQAQAAAAAAAAAAAAAAAAAAAAD/xAAWAQEBAQAAAAAAAAAAAAAAAAAKCAn/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwAXpTb+CGVQNe//2Q==";
            var reserved = 0;
            var image = ObjectTexturePreparation.TryDecode(Convert.FromBase64String(jpeg), bytes => { reserved += bytes; return true; }, _ => Assert.Fail("Valid JPEG released its reservation."), maximumEdge: 8);

            Assert.That(image, Is.Not.Null);
            Assert.That(image.Width, Is.EqualTo(4));
            Assert.That(image.Height, Is.EqualTo(8));
            Assert.That(reserved, Is.EqualTo(4 * 8 * 3));
            Assert.That(image.Data.Length, Is.EqualTo(reserved));
            Assert.That(image.Data[0], Is.GreaterThan(240));
            Assert.That(image.Data[2], Is.LessThan(15));
            Assert.That(image.Data[4 * 4 * 3], Is.LessThan(15));
            Assert.That(image.Data[4 * 4 * 3 + 2], Is.GreaterThan(240));
        }

        [Test]
        public void FlipVerticallyReversesPngRowsForUnityBottomUpUpload()
        {
            var image = ObjectTexturePreparation.TryDecode(Convert.FromBase64String(TwoRows), flipVertically: true);

            Assert.That(image, Is.Not.Null);
            Assert.That(image.Width, Is.EqualTo(1));
            Assert.That(image.Height, Is.EqualTo(2));
            CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 64, 255, 0, 0, 255 }, image.Data);
        }

        [Test]
        public void DownscalesAndFlipsVerticallyForSplineTextures()
        {
            const string jpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAQAAgDAREAAhEBAxEB/8QAFAABAAAAAAAAAAAAAAAAAAAACP/EABQQAQAAAAAAAAAAAAAAAAAAAAD/xAAWAQEBAQAAAAAAAAAAAAAAAAAKCAn/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwAXpTb+CGVQNe//2Q==";
            var image = ObjectTexturePreparation.TryDecode(Convert.FromBase64String(jpeg), maximumEdge: 8, flipVertically: true);

            Assert.That(image, Is.Not.Null);
            Assert.That(image.Width, Is.EqualTo(4));
            Assert.That(image.Height, Is.EqualTo(8));
            // Top and bottom halves swap when flipped: row 0 is now blue, row 4 is now red.
            Assert.That(image.Data[0], Is.LessThan(15));
            Assert.That(image.Data[2], Is.GreaterThan(240));
            Assert.That(image.Data[4 * 4 * 3], Is.GreaterThan(240));
            Assert.That(image.Data[4 * 4 * 3 + 2], Is.LessThan(15));
        }

        [Test]
        public void EncodedRgba32PreviewRoundtripsThroughTryDecodeWithVerticalFlip()
        {
            var topDown = new byte[]
            {
                10, 20, 30, 40, 50, 60, 70, 80,
                90, 100, 110, 120, 130, 140, 150, 255
            };
            var png = OmsiPng.EncodeRgba32(2, 2, topDown);
            var decodedBottomUp = ObjectTexturePreparation.TryDecode(png, maximumEdge: 128, flipVertically: true);

            Assert.That(decodedBottomUp, Is.Not.Null);
            Assert.That(decodedBottomUp.Width, Is.EqualTo(2));
            Assert.That(decodedBottomUp.Height, Is.EqualTo(2));
            CollectionAssert.AreEqual(new byte[]
            {
                90, 100, 110, 120, 130, 140, 150, 255,
                10, 20, 30, 40, 50, 60, 70, 80
            }, decodedBottomUp.Data);
        }
    }
}
