using System;

namespace CX_RAI.Services
{
    internal static class CompatibleEffectPixels
    {
        // Opaque BGRA glass texture. CPU generation needs no composition effects or desktop capture.
        internal static byte[] Material(int width, int height, byte red, byte green, byte blue, double transparency, double dimming)
        {
            ValidateSize(width, height);
            transparency = Unit(transparency); dimming = Unit(dimming);
            var pixels = new byte[checked(width * height * 4)];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    double dx = (double)x / width - .22, dy = (double)y / height - .18;
                    double light = Math.Exp(-(dx * dx + dy * dy) * 5) * (10 + 18 * transparency);
                    int noise = (int)(((uint)(x * 1973 + y * 9277 + 89173) * 16807u) >> 28) - 8;
                    double shade = (light + noise * .3 - 6) * (1 - dimming);
                    int index = (y * width + x) * 4;
                    pixels[index] = Channel(blue * (1 - dimming) + shade);
                    pixels[index + 1] = Channel(green * (1 - dimming) + shade);
                    pixels[index + 2] = Channel(red * (1 - dimming) + shade);
                    pixels[index + 3] = 255;
                }
            return pixels;
        }

        // The radial field is invisible except through a continuous one-DIP hollow
        // border. Reuse and clear the buffer so moving a pointer leaves no trail.
        internal static void Border(byte[] pixels, int width, int height, double pointerX, double pointerY,
            double logicalWidth, double logicalHeight, double radius)
        {
            ValidateSize(width, height);
            if (pixels == null || pixels.Length != checked(width * height * 4)) throw new ArgumentException("pixels");
            Array.Clear(pixels, 0, pixels.Length);
            if (!(logicalWidth > 0) || !(logicalHeight > 0) || !(radius > 0) ||
                double.IsInfinity(logicalWidth) || double.IsInfinity(logicalHeight) || double.IsInfinity(radius) ||
                double.IsNaN(pointerX) || double.IsNaN(pointerY) || double.IsInfinity(pointerX) || double.IsInfinity(pointerY)) return;
            double scaleX = logicalWidth / width, scaleY = logicalHeight / height;
            double radiusSquared = radius * radius;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    // Fractional coverage preserves the one-DIP mask when a very
                    // large control is downsampled to the bounded fallback bitmap.
                    double coverageX = Unit((1 - Math.Min(x, width - 1 - x) * scaleX) / scaleX);
                    double coverageY = Unit((1 - Math.Min(y, height - 1 - y) * scaleY) / scaleY);
                    double coverage = Math.Max(coverageX, coverageY);
                    if (coverage <= 0) continue;
                    double dx = (x + .5) * scaleX - pointerX, dy = (y + .5) * scaleY - pointerY;
                    double falloff = Math.Max(0, 1 - (dx * dx + dy * dy) / radiusSquared);
                    byte alpha = Channel(217 * falloff * falloff * coverage);
                    int index = (y * width + x) * 4;
                    pixels[index] = pixels[index + 1] = pixels[index + 2] = pixels[index + 3] = alpha;
                }
        }

        private static double Unit(double value) => double.IsNaN(value) || double.IsInfinity(value) ? 0 : Math.Max(0, Math.Min(1, value));
        private static byte Channel(double value) => (byte)Math.Max(0, Math.Min(255, Math.Round(value)));
        private static void ValidateSize(int width, int height)
        {
            if (width < 1 || height < 1 || width > 1024 || height > 1024) throw new ArgumentOutOfRangeException("width");
        }
    }
}
