using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Imaging;

namespace MicaNativeHarness.Harness
{
    internal static class HarnessScreenshot
    {
        public static async Task<string> CaptureAsync(FrameworkElement element, string tag, string stamp)
        {
            if (element == null) return "no-element";
            try
            {
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(element);
                var buffer = await bitmap.GetPixelsAsync();
                byte[] pixels = buffer.ToArray();

                ulong hash = 14695981039346656037UL;
                for (int i = 0; i < pixels.Length; i++)
                {
                    hash ^= pixels[i];
                    hash *= 1099511628211UL;
                }

                SoftwareBitmap software = SoftwareBitmap.CreateCopyFromBuffer(
                    pixels.AsBuffer(), BitmapPixelFormat.Bgra8, bitmap.PixelWidth, bitmap.PixelHeight, BitmapAlphaMode.Premultiplied);
                using (var stream = new InMemoryRandomAccessStream())
                {
                    BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetSoftwareBitmap(software);
                    await encoder.FlushAsync();
                    stream.Seek(0);

                    var reader = new DataReader(stream.GetInputStreamAt(0));
                    uint size = (uint)stream.Size;
                    await reader.LoadAsync(size);
                    var bytes = new byte[size];
                    reader.ReadBytes(bytes);

                    StorageFolder baseFolder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                        "mica-native-harness", CreationCollisionOption.OpenIfExists);
                    StorageFolder folder = await baseFolder.CreateFolderAsync("screenshots", CreationCollisionOption.OpenIfExists);
                    string fileName = tag + "-" + stamp + ".png";
                    StorageFile file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteBytesAsync(file, bytes);
                    return file.Path + "|pixel_fnv1a=" + hash.ToString("x16") + "|" + bitmap.PixelWidth + "x" + bitmap.PixelHeight;
                }
            }
            catch (Exception exception)
            {
                return "screenshot-unavailable:" + exception.GetType().Name;
            }
        }
    }
}