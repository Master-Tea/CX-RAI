using System;
using System.Runtime.InteropServices;
using Windows.Foundation.Metadata;
using Windows.UI.Composition;

namespace CX_RAI.Services
{
    internal static class WallpaperBackdropInterop
    {
        // The app still targets the 19041 SDK/WP10. Query this Win11 interface only
        // after the runtime capability check rather than raising the minimum SDK/OS.
        [ComImport, System.Runtime.InteropServices.Guid("0D8FB190-F122-5B8D-9FDD-543B0D8EB7F3"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        private interface ICompositorWithBlurredWallpaperBackdropBrush
        {
            [PreserveSig]
            int TryCreateBlurredWallpaperBackdropBrush(out IntPtr brush);
        }

        internal static CompositionBackdropBrush TryCreate(Compositor compositor)
        {
            if (!ApiInformation.IsMethodPresent("Windows.UI.Composition.Compositor", "TryCreateBlurredWallpaperBackdropBrush"))
                return null;
            IntPtr pointer = IntPtr.Zero;
            try
            {
                int result = ((ICompositorWithBlurredWallpaperBackdropBrush)(object)compositor)
                    .TryCreateBlurredWallpaperBackdropBrush(out pointer);
                return result >= 0 && pointer != IntPtr.Zero
                    ? Marshal.GetObjectForIUnknown(pointer) as CompositionBackdropBrush : null;
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[Material] Wallpaper backdrop unavailable: " + error.GetType().Name);
                return null;
            }
            finally
            {
                if (pointer != IntPtr.Zero) Marshal.Release(pointer);
            }
        }
    }
}
