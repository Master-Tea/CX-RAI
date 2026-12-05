using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.UI;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace CX_RAI.Services
{
    // This is an explicitly reported texture fallback, not a capture of the desktop.
    internal static class CompatibleMaterialRenderer
    {
        private static readonly ConditionalWeakTable<ImageBrush, Appearance> States = new ConditionalWeakTable<ImageBrush, Appearance>();

        internal static Brush Create(Color tint, double opacity, double dimming)
        {
            var brush = new ImageBrush { Stretch = Stretch.Fill };
            Update(brush, tint, opacity, dimming);
            return brush;
        }

        internal static void Update(Brush brush, Color tint, double opacity, double dimming)
        {
            var image = brush as ImageBrush;
            if (image == null) return;
            var state = States.GetValue(image, ignored => new Appearance());
            if (state.Bitmap != null && state.Tint.Equals(tint) && state.Opacity == opacity && state.Dimming == dimming) return;
            if (state.Bitmap == null) state.Bitmap = new WriteableBitmap(128, 128);
            byte[] pixels = CompatibleEffectPixels.Material(128, 128, tint.R, tint.G, tint.B, 1 - opacity, dimming);
            using (var stream = state.Bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
            state.Bitmap.Invalidate();
            image.ImageSource = state.Bitmap;
            state.Tint = tint; state.Opacity = opacity; state.Dimming = dimming;
        }

        private sealed class Appearance
        {
            internal WriteableBitmap Bitmap;
            internal Color Tint;
            internal double Opacity, Dimming;
        }
    }
}
