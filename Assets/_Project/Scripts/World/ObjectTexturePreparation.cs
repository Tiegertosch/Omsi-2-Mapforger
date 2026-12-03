using System;
using System.IO;
using StbImageSharp;

namespace OmsiMapEditor.World
{
    internal static class ObjectTexturePreparation
    {
        // Keep the existing texture resolution; larger inputs use Unity's legacy decoder.
        private const int MaximumEdge = 2048;

        public static ImageResult TryDecode(byte[] encoded, Func<int, bool> reserve, Action<int> release)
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
                    info.Value.Width > MaximumEdge || info.Value.Height > MaximumEdge)
                    return null;
                // Leave uncommon JPEG color spaces to Unity's decoder.
                if (jpeg && info.Value.ColorComponents != ColorComponents.RedGreenBlue &&
                    info.Value.ColorComponents != ColorComponents.Grey)
                    return null;
                var components = jpeg ? ColorComponents.RedGreenBlue : ColorComponents.RedGreenBlueAlpha;
                var requiredBytes = info.Value.Width * info.Value.Height * (int)components;
                if (!reserve(requiredBytes))
                    return null;
                byteCount = requiredBytes;
                input.Position = 0;
                var image = ImageResult.FromStream(input, components);
                if (image.Width != info.Value.Width || image.Height != info.Value.Height || image.Data.Length != byteCount)
                    return null;
                // Stb returns top-to-bottom rows, matching the renderer's existing Direct3D UV convention.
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
                    release(byteCount);
            }
        }
    }
}
