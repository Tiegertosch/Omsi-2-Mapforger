using System;
using System.IO;
using StbImageSharp;

namespace OmsiMapEditor.World
{
    internal static class ObjectTexturePreparation
    {
        // Match MapObjectRenderer.MaximumTextureSize; decode up to 4K on workers and downscale before retaining.
        private const int DefaultMaximumEdge = 1024;
        private const int MaximumInputEdge = 4096;

        public static ImageResult TryDecode(byte[] encoded, int maximumEdge = DefaultMaximumEdge, bool flipVertically = false)
        {
            return TryDecode(encoded, null, null, maximumEdge, flipVertically);
        }

        public static ImageResult TryDecode(byte[] encoded, Func<int, bool> reserve, Action<int> release, int maximumEdge = DefaultMaximumEdge, bool flipVertically = false)
        {
            if (encoded == null || encoded.Length < 8)
                return null;
            var png = encoded[0] == 137 && encoded[1] == 80 && encoded[2] == 78 && encoded[3] == 71 &&
                      encoded[4] == 13 && encoded[5] == 10 && encoded[6] == 26 && encoded[7] == 10;
            var jpeg = encoded[0] == 255 && encoded[1] == 216 && encoded[2] == 255;
            if (!png && !jpeg)
                return null;

            var byteCount = 0;
            var retained = false;
            try
            {
                using var input = new MemoryStream(encoded, writable: false);
                var info = ImageInfo.FromStream(input);
                if (!info.HasValue || info.Value.BitsPerChannel != 8 ||
                    info.Value.Width <= 0 || info.Value.Height <= 0 ||
                    info.Value.Width > MaximumInputEdge || info.Value.Height > MaximumInputEdge)
                    return null;
                // Leave uncommon JPEG color spaces to Unity's decoder.
                if (jpeg && info.Value.ColorComponents != ColorComponents.RedGreenBlue &&
                    info.Value.ColorComponents != ColorComponents.Grey)
                    return null;
                var components = jpeg ? ColorComponents.RedGreenBlue : ColorComponents.RedGreenBlueAlpha;
                var channels = (int)components;
                ComputeReducedSize(info.Value.Width, info.Value.Height, maximumEdge, out var targetWidth, out var targetHeight, out var shift);
                var requiredBytes = targetWidth * targetHeight * channels;
                if (reserve != null)
                {
                    if (!reserve(requiredBytes))
                        return null;
                    byteCount = requiredBytes;
                }
                input.Position = 0;
                var image = ImageResult.FromStream(input, components);
                if (image.Width != info.Value.Width || image.Height != info.Value.Height ||
                    image.Data.Length != info.Value.Width * info.Value.Height * channels)
                    return null;
                if (shift > 0)
                {
                    image.Data = ReducePixels(image.Data, image.Width, targetWidth, targetHeight, channels, shift);
                    image.Width = targetWidth;
                    image.Height = targetHeight;
                }
                // Stb returns top-to-bottom rows (matching Direct3D UV convention); flip when bottom-up Unity rows are expected.
                if (flipVertically && image.Height > 1)
                    FlipRowsVertically(image.Data, image.Width, image.Height, channels);
                retained = true;
                return image;
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                return null;
            }
            finally
            {
                if (!retained && byteCount != 0)
                    release?.Invoke(byteCount);
            }
        }

        private static void FlipRowsVertically(byte[] pixels, int width, int height, int channels)
        {
            var rowBytes = width * channels;
            var scratch = new byte[rowBytes];
            for (var top = 0; top < height / 2; top++)
            {
                var bottom = height - 1 - top;
                var topOffset = top * rowBytes;
                var bottomOffset = bottom * rowBytes;
                Buffer.BlockCopy(pixels, topOffset, scratch, 0, rowBytes);
                Buffer.BlockCopy(pixels, bottomOffset, pixels, topOffset, rowBytes);
                Buffer.BlockCopy(scratch, 0, pixels, bottomOffset, rowBytes);
            }
        }

        private static void ComputeReducedSize(int width, int height, int maximumEdge, out int targetWidth, out int targetHeight, out int shift)
        {
            targetWidth = width;
            targetHeight = height;
            shift = 0;
            if (maximumEdge <= 0)
                return;
            while ((targetWidth > maximumEdge || targetHeight > maximumEdge) && targetWidth > 1 && targetHeight > 1)
            {
                targetWidth >>= 1;
                targetHeight >>= 1;
                shift++;
            }
        }

        private static byte[] ReducePixels(byte[] source, int sourceWidth, int targetWidth, int targetHeight, int channels, int shift)
        {
            var step = 1 << shift;
            var count = step * step;
            var halfCount = count / 2;
            var pixels = new byte[targetWidth * targetHeight * channels];
            for (var y = 0; y < targetHeight; y++)
            {
                var startY = y * step;
                for (var x = 0; x < targetWidth; x++)
                {
                    var startX = x * step;
                    var target = (y * targetWidth + x) * channels;
                    for (var channel = 0; channel < channels; channel++)
                    {
                        var sum = 0;
                        for (var dy = 0; dy < step; dy++)
                        {
                            var rowBase = ((startY + dy) * sourceWidth + startX) * channels + channel;
                            for (var dx = 0; dx < step; dx++)
                                sum += source[rowBase + dx * channels];
                        }
                        pixels[target + channel] = (byte)((sum + halfCount) / count);
                    }
                }
            }
            return pixels;
        }
    }
}
