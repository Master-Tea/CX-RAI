using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.ApplicationModel.Core;
using Windows.Foundation.Metadata;
using Windows.Storage;
using Windows.Graphics.Imaging;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    /// <summary>
    /// 个性化界面背景：本机图片 + 亮度和模糊度，应用到所有页面；设置先仅保存在本机。
    /// 云同步预留：Changed 事件 + ExportToSyncJson/TryImportFromSyncJson；
    /// 图片本体保存在 LocalFolder，云同步层如需同步需单独传输文件。
    /// </summary>
    public static class BackgroundPersonalizationService
    {
        public const string ModeDefault = "default";
        public const string ModeImage = "image";

        private const string ModeKey = "RAI_BackgroundMode";
        private const string BrightnessKey = "RAI_BackgroundBrightness";
        private const string LegacyOpacityKey = "RAI_BackgroundOpacity";
        private const string BlurRadiusKey = "RAI_BackgroundBlurRadius";
        private const string ImageKey = "RAI_BackgroundImageFile";
        private const string ImageFileStem = "rai-custom-background";
        private const long MaximumImageBytes = 32L * 1024 * 1024;
        private const int MaximumBackgroundBlurRadius = 24;
        private const uint MaximumBlurImageDimension = 1600;
        private static readonly SemaphoreSlim ImageUpdateGate = new SemaphoreSlim(1, 1);
        private static readonly SemaphoreSlim BlurImageGate = new SemaphoreSlim(1, 1);
        private static readonly SemaphoreSlim BlurSettingGate = new SemaphoreSlim(1, 1);
        private const string PageHeaderSurfaceTag = "PageHeaderSurface";

        private static readonly object StateLock = new object();
        private static readonly ConditionalWeakTable<Frame, object> ObservedFrames = new ConditionalWeakTable<Frame, object>();
        private static readonly ConditionalWeakTable<Page, object> ObservedPages = new ConditionalWeakTable<Page, object>();
        private static readonly ConditionalWeakTable<Page, PageBackgroundState> OriginalBackgrounds = new ConditionalWeakTable<Page, PageBackgroundState>();
        private static readonly ConditionalWeakTable<FrameworkElement, HeaderBackgroundState> OriginalHeaderBackgrounds = new ConditionalWeakTable<FrameworkElement, HeaderBackgroundState>();
        private static readonly ConditionalWeakTable<FrameworkElement, object> ObservedSidebarSurfaces = new ConditionalWeakTable<FrameworkElement, object>();
        private static readonly ConditionalWeakTable<FrameworkElement, HeaderBackgroundState> OriginalSidebarBackgrounds = new ConditionalWeakTable<FrameworkElement, HeaderBackgroundState>();
        private static readonly ConditionalWeakTable<FrameworkElement, object> ObservedTitleBarSurfaces = new ConditionalWeakTable<FrameworkElement, object>();
        private static readonly ConditionalWeakTable<FrameworkElement, HeaderBackgroundState> OriginalTitleBarBackgrounds = new ConditionalWeakTable<FrameworkElement, HeaderBackgroundState>();
        private static readonly ConditionalWeakTable<Frame, object> ObservedBaseFrames = new ConditionalWeakTable<Frame, object>();
        [ThreadStatic]
        private static SolidColorBrush _transparentHeaderBrush;
        private static SolidColorBrush TransparentHeaderBrush =>
            _transparentHeaderBrush ?? (_transparentHeaderBrush = new SolidColorBrush(Colors.Transparent));
        [ThreadStatic]
        private static SolidColorBrush _brightnessBaseBrush;
        private static SolidColorBrush BrightnessBaseBrush =>
            _brightnessBaseBrush ?? (_brightnessBaseBrush = new SolidColorBrush(Colors.Black));
        private static readonly object BrushCacheLock = new object();
        [ThreadStatic]
        private static Brush CachedBackgroundBrush;
        [ThreadStatic]
        private static string CachedBackgroundKey;
        // 图片解码源按图片缓存：改亮度只换笔刷，不再重新解码。
        private static readonly object ImageSourceLock = new object();
        [ThreadStatic]
        private static BitmapImage CachedImageSource;
        [ThreadStatic]
        private static string CachedImageSourceName;
        private static byte[] CachedImagePixelData;
        private static uint CachedImagePixelWidth;
        private static uint CachedImagePixelHeight;
        private static string CachedImagePixelDataName;
        [ThreadStatic]
        private static WriteableBitmap CachedBlurredImageSource;
        [ThreadStatic]
        private static string CachedBlurredImageSourceName;
        [ThreadStatic]
        private static int CachedBlurredImageRadius;
        // 每个窗口（Dispatcher 线程）独立合并刷新，避免多窗口时互相吞掉刷新请求。
        private static readonly HashSet<CoreDispatcher> ScheduledRefreshes = new HashSet<CoreDispatcher>();
        private static readonly ConditionalWeakTable<Window, WindowLifecycleState> WindowLifecycles =
            new ConditionalWeakTable<Window, WindowLifecycleState>();

        /// <summary>云同步预留：设置变化（含未来远端导入）后触发，订阅方可上传。</summary>
        public static event EventHandler Changed;

        public static string GetMode()
        {
            return NormalizeMode(ReadString(ModeKey, ModeDefault));
        }

        public static void SetMode(string mode)
        {
            SaveString(ModeKey, NormalizeMode(mode));
            RaiseChanged();
        }

        /// <summary>图片背景亮度，范围 0..1；读取旧版不透明度设置时会迁移其数值。</summary>
        public static double GetBrightness()
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                if (values.ContainsKey(BrightnessKey) && values[BrightnessKey] is double brightness)
                    return ClampBrightness(brightness);

                if (values.ContainsKey(LegacyOpacityKey) && values[LegacyOpacityKey] is double legacyOpacity)
                {
                    brightness = ClampBrightness(legacyOpacity);
                    values[BrightnessKey] = brightness;
                    values.Remove(LegacyOpacityKey);
                    return brightness;
                }
            }
            catch
            {
            }

            return 1;
        }

        public static void SetBrightness(double brightness)
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                values[BrightnessKey] = ClampBrightness(brightness);
                values.Remove(LegacyOpacityKey);
            }
            catch
            {
            }

            RaiseChanged();
        }

        public static int GetBackgroundBlurRadius()
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings.Values;
                if (values.ContainsKey(BlurRadiusKey))
                    return ClampBlurRadius(Convert.ToInt32(values[BlurRadiusKey]));
            }
            catch
            {
            }

            return 0;
        }

        public static async Task SetBackgroundBlurRadiusAsync(int blurRadius)
        {
            int normalizedRadius = ClampBlurRadius(blurRadius);
            await BlurSettingGate.WaitAsync();
            try
            {
                int previousRadius = GetBackgroundBlurRadius();
                try
                {
                    ApplicationData.Current.LocalSettings.Values[BlurRadiusKey] = normalizedRadius;
                    string imageName = GetImageFileName();
                    if (normalizedRadius > 0 && IsCustomActive() && !string.IsNullOrWhiteSpace(imageName))
                    {
                        StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync(imageName);
                        await EnsureBlurredImageSourceAsync(file, normalizedRadius,
                            () => IsCurrentViewImage(imageName, normalizedRadius));
                    }
                    else if (normalizedRadius == 0)
                    {
                        ClearBlurImageCache();
                    }
                }
                catch
                {
                    try { ApplicationData.Current.LocalSettings.Values[BlurRadiusKey] = previousRadius; } catch { }
                    throw;
                }

                lock (BrushCacheLock)
                {
                    CachedBackgroundBrush = null;
                    CachedBackgroundKey = null;
                }
                RaiseChanged();
            }
            finally
            {
                BlurSettingGate.Release();
            }
        }

        public static string GetImageFileName()
        {
            string name = ReadString(ImageKey, null);
            if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) ||
                !name.StartsWith(ImageFileStem + ".", StringComparison.OrdinalIgnoreCase)) return null;
            string extension = Path.GetExtension(name).ToLowerInvariant();
            return new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" }.Contains(extension) ? name : null;
        }

        public static bool HasImage()
        {
            return !string.IsNullOrWhiteSpace(GetImageFileName());
        }

        public static Uri GetImageUri()
        {
            try
            {
                string name = GetImageFileName();
                if (string.IsNullOrWhiteSpace(name) ||
                    !File.Exists(Path.Combine(ApplicationData.Current.LocalFolder.Path, name)))
                    return null;

                return new Uri("ms-appdata:///local/" + Uri.EscapeDataString(name));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>把选中的图片复制到本机应用目录并切换到图片背景。</summary>
        public static async Task<bool> SetImageAsync(StorageFile file)
        {
            if (file == null) return false;
            await ImageUpdateGate.WaitAsync();
            StorageFile copied = null;
            try
            {
                var properties = await file.GetBasicPropertiesAsync();
                if (properties.Size == 0 || properties.Size > MaximumImageBytes)
                    throw new InvalidOperationException(UiText.Get("请选择不超过 32 MB 的有效图片。", "Choose a valid image no larger than 32 MB.", "請選擇不超過 32 MB 的有效圖片。"));
                string extension = (Path.GetExtension(file.Name) ?? string.Empty).ToLowerInvariant();
                if (!new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" }.Contains(extension))
                    throw new InvalidOperationException(UiText.Get("不支持该图片格式。", "Unsupported image format.", "不支援此圖片格式。"));
                using (var stream = await file.OpenReadAsync())
                {
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 ||
                        (long)decoder.PixelWidth * decoder.PixelHeight > 64L * 1024 * 1024)
                        throw new InvalidOperationException(UiText.Get("图片尺寸过大，请缩小后再试。", "The image dimensions are too large. Resize it and try again.", "圖片尺寸過大，請縮小後再試。"));
                }
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                // Stage and validate before replacing the preference; a failed copy must not remove the existing background.
                copied = await file.CopyAsync(folder, ImageFileStem + "." + Guid.NewGuid().ToString("N") + extension, NameCollisionOption.FailIfExists);
                // 先把新图完整解码好，再切换设置：首帧就有图，不会闪过下层纯色。
                await PreloadImageSourceAsync(copied);
                ApplicationData.Current.LocalSettings.Values[ImageKey] = copied.Name;
                ApplicationData.Current.LocalSettings.Values[ModeKey] = ModeImage;
                RaiseChanged();
                // 先让刷新把各页面切到新图，再删旧文件；否则旧 BitmapImage 仍占用文件导致删除失败并残留。
                _ = DeleteOldImageFilesLaterAsync(folder, copied.Name);
                return true;
            }
            catch
            {
                if (copied != null && GetImageFileName() != copied.Name)
                    try { await copied.DeleteAsync(); } catch { }
                throw;
            }
            finally { ImageUpdateGate.Release(); }
        }

        public static async Task ClearImageAsync()
        {
            await ImageUpdateGate.WaitAsync();
            try
            {
                ApplicationData.Current.LocalSettings.Values.Remove(ImageKey);
                InvalidateImageSource();
                try { await DeleteImageFilesAsync(ApplicationData.Current.LocalFolder); } catch { }
                RaiseChanged();
            }
            finally { ImageUpdateGate.Release(); }
        }

        /// <summary>预解码并缓存新图片（在切换设置前调用，保证首帧就有图）。</summary>
        private static async Task PreloadImageSourceAsync(StorageFile file)
        {
            if (file == null)
                return;

            var window = Window.Current;
            if (window == null) return;
            var state = ObserveWindow(window);
            Func<bool> isCurrentView = () => !state.Closed && ReferenceEquals(Window.Current, window);
            if (!isCurrentView()) return;
            using (var stream = await file.OpenReadAsync())
            {
                if (!isCurrentView()) return;
                var source = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = 2560 };
                await source.SetSourceAsync(stream);
                if (!isCurrentView()) return;
                lock (ImageSourceLock)
                {
                    CachedImageSource = source;
                    CachedImageSourceName = file.Name;
                    CachedImagePixelData = null;
                    CachedImagePixelDataName = null;
                    CachedBlurredImageSource = null;
                    CachedBlurredImageSourceName = null;
                    CachedBlurredImageRadius = 0;
                }
            }

            // 图源换代后旧笔刷作废，下一次按新图源重建。
            lock (BrushCacheLock)
            {
                CachedBackgroundBrush = null;
                CachedBackgroundKey = null;
            }

            int blurRadius = GetBackgroundBlurRadius();
            if (blurRadius > 0)
            {
                try { await EnsureBlurredImageSourceAsync(file, blurRadius); } catch { }
            }
        }

        private static ImageSource GetOrCreateImageSource(string name, int blurRadius)
        {
            lock (ImageSourceLock)
            {
                if (blurRadius > 0 && CachedBlurredImageSource != null &&
                    string.Equals(CachedBlurredImageSourceName, name, StringComparison.OrdinalIgnoreCase) &&
                    CachedBlurredImageRadius == blurRadius)
                    return CachedBlurredImageSource;

                if (CachedImageSource != null &&
                    string.Equals(CachedImageSourceName, name, StringComparison.OrdinalIgnoreCase))
                    return CachedImageSource;
            }

            var created = new BitmapImage(new Uri("ms-appdata:///local/" + Uri.EscapeDataString(name)))
            {
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelWidth = 2560
            };
            lock (ImageSourceLock)
            {
                CachedImageSource = created;
                CachedImageSourceName = name;
            }
            return created;
        }

        private static void ClearBlurImageCache()
        {
            lock (ImageSourceLock)
            {
                CachedImagePixelData = null;
                CachedImagePixelDataName = null;
                CachedImagePixelWidth = 0;
                CachedImagePixelHeight = 0;
                CachedBlurredImageSource = null;
                CachedBlurredImageSourceName = null;
                CachedBlurredImageRadius = 0;
            }
            lock (BrushCacheLock)
            {
                CachedBackgroundBrush = null;
                CachedBackgroundKey = null;
            }
        }

        private static async Task EnsureBlurredImageSourceAsync(StorageFile file, int blurRadius, Func<bool> canPublish = null)
        {
            if (file == null || blurRadius <= 0)
                return;

            var window = Window.Current;
            if (window == null) return;
            var state = ObserveWindow(window);
            var requestCanPublish = canPublish;
            canPublish = () => !state.Closed && ReferenceEquals(Window.Current, window) &&
                (requestCanPublish == null || requestCanPublish());
            await BlurImageGate.WaitAsync();
            try
            {
                if (canPublish != null && !canPublish())
                    return;
                lock (ImageSourceLock)
                {
                    if (CachedBlurredImageSource != null &&
                        string.Equals(CachedBlurredImageSourceName, file.Name, StringComparison.OrdinalIgnoreCase) &&
                        CachedBlurredImageRadius == blurRadius)
                        return;
                }

                byte[] sourcePixels = null;
                uint width = 0;
                uint height = 0;
                lock (ImageSourceLock)
                {
                    if (string.Equals(CachedImagePixelDataName, file.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        sourcePixels = CachedImagePixelData;
                        width = CachedImagePixelWidth;
                        height = CachedImagePixelHeight;
                    }
                }

                if (sourcePixels == null)
                {
                    DecodedImagePixels decoded = await Task.Run(() => DecodeImagePixelsAsync(file));
                    sourcePixels = decoded.Pixels;
                    width = decoded.Width;
                    height = decoded.Height;
                    lock (ImageSourceLock)
                    {
                        CachedImagePixelData = sourcePixels;
                        CachedImagePixelDataName = file.Name;
                        CachedImagePixelWidth = width;
                        CachedImagePixelHeight = height;
                    }
                }

                if (canPublish != null && !canPublish())
                    return;
                byte[] blurredPixels = await Task.Run(() => BlurImagePixels(
                    sourcePixels, (int)width, (int)height, blurRadius));
                // Decode/blur run off-thread; XAML bitmap creation stays on this view.
                if (canPublish != null && !canPublish())
                    return;
                var blurredSource = new WriteableBitmap((int)width, (int)height);
                using (Stream pixelStream = blurredSource.PixelBuffer.AsStream())
                    pixelStream.Write(blurredPixels, 0, blurredPixels.Length);
                blurredSource.Invalidate();

                lock (ImageSourceLock)
                {
                    CachedBlurredImageSource = blurredSource;
                    CachedBlurredImageSourceName = file.Name;
                    CachedBlurredImageRadius = blurRadius;
                }
            }
            finally
            {
                BlurImageGate.Release();
            }
        }

        private static async Task<DecodedImagePixels> DecodeImagePixelsAsync(StorageFile file)
        {
            using (var stream = await file.OpenReadAsync())
            {
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
                double scale = Math.Min(1d, MaximumBlurImageDimension /
                    (double)Math.Max(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight));
                uint width = (uint)Math.Max(1, Math.Round(decoder.OrientedPixelWidth * scale));
                uint height = (uint)Math.Max(1, Math.Round(decoder.OrientedPixelHeight * scale));
                var transform = new BitmapTransform { ScaledWidth = width, ScaledHeight = height };
                PixelDataProvider pixelData = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.ColorManageToSRgb);
                byte[] pixels = pixelData.DetachPixelData();
                if (pixels.Length != checked((int)(width * height * 4)))
                    throw new InvalidOperationException("Unexpected background image pixel data size.");

                return new DecodedImagePixels { Pixels = pixels, Width = width, Height = height };
            }
        }

        private static byte[] BlurImagePixels(byte[] source, int width, int height, int radius)
        {
            var horizontal = new byte[source.Length];
            var result = new byte[source.Length];
            int windowSize = radius * 2 + 1;

            for (int y = 0; y < height; y++)
            {
                int rowOffset = y * width * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    int sum = 0;
                    for (int offset = -radius; offset <= radius; offset++)
                        sum += source[rowOffset + Math.Max(0, Math.Min(width - 1, offset)) * 4 + channel];

                    for (int x = 0; x < width; x++)
                    {
                        horizontal[rowOffset + x * 4 + channel] = (byte)(sum / windowSize);
                        int removeX = Math.Max(0, x - radius);
                        int addX = Math.Min(width - 1, x + radius + 1);
                        sum += source[rowOffset + addX * 4 + channel] - source[rowOffset + removeX * 4 + channel];
                    }
                }
            }

            for (int x = 0; x < width; x++)
            {
                for (int channel = 0; channel < 4; channel++)
                {
                    int sum = 0;
                    for (int offset = -radius; offset <= radius; offset++)
                        sum += horizontal[Math.Max(0, Math.Min(height - 1, offset)) * width * 4 + x * 4 + channel];

                    for (int y = 0; y < height; y++)
                    {
                        result[y * width * 4 + x * 4 + channel] = (byte)(sum / windowSize);
                        int removeY = Math.Max(0, y - radius);
                        int addY = Math.Min(height - 1, y + radius + 1);
                        sum += horizontal[addY * width * 4 + x * 4 + channel] -
                            horizontal[removeY * width * 4 + x * 4 + channel];
                    }
                }
            }

            return result;
        }

        private static void InvalidateImageSource()
        {
            lock (ImageSourceLock)
            {
                CachedImageSource = null;
                CachedImageSourceName = null;
                CachedImagePixelData = null;
                CachedImagePixelDataName = null;
                CachedBlurredImageSource = null;
                CachedBlurredImageSourceName = null;
                CachedBlurredImageRadius = 0;
            }
            lock (BrushCacheLock)
            {
                CachedBackgroundBrush = null;
                CachedBackgroundKey = null;
            }
        }

        /// <summary>当前设置是否会产生自定义背景（不创建图片笔刷，供频繁检测使用）。</summary>
        public static bool IsCustomActive()
        {
            try
            {
                if (UiStyleService.IsMdl2 && MaterialEffectService.IsHighContrastActive())
                    return false;
                if (!string.Equals(GetMode(), ModeImage, StringComparison.Ordinal))
                    return false;

                string name = GetImageFileName();
                return !string.IsNullOrWhiteSpace(name) &&
                    File.Exists(Path.Combine(ApplicationData.Current.LocalFolder.Path, name));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>共享的透明笔刷，供嵌套 Page 透出根 Page 的唯一背景图层。</summary>
        public static Brush TransparentBrush => TransparentHeaderBrush;

        /// <summary>
        /// 每个窗口只有根 Frame.Content 页面绘制图片背景；ContentFrame/设置子页面透明透出根页面。
        /// 这样降低亮度时不会把同一张图叠加两次，也不会保留旧页面图层。
        /// </summary>
        public static bool IsRootPage(Page page)
        {
            try
            {
                return page != null && Window.Current?.Content is Frame frame &&
                    ReferenceEquals(frame.Content, page);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 根据当前设置返回页面背景笔刷；默认模式或图片缺失时返回 false。
        /// 笔刷按“文件名+亮度+模糊度”缓存并复用：刷新（导航、主题切换、云母重刷）时不再重建
        /// BitmapImage，避免新图尚未解码时页面短暂/概率性露出下层纯色。
        /// </summary>
        public static bool TryGetBrush(out Brush brush)
        {
            brush = null;
            try
            {
                if (UiStyleService.IsMdl2 && MaterialEffectService.IsHighContrastActive())
                    return false;
                string mode = GetMode();
                if (!string.Equals(mode, ModeImage, StringComparison.Ordinal))
                    return false;

                // 设置备份导入或文件被清理后，图片文件可能缺失，此时回退系统背景。
                string name = GetImageFileName();
                if (string.IsNullOrWhiteSpace(name) ||
                    !File.Exists(Path.Combine(ApplicationData.Current.LocalFolder.Path, name)))
                    return false;

                double brightness = GetBrightness();
                int blurRadius = GetBackgroundBlurRadius();
                string cacheKey = name + "|" + Math.Round(brightness * 10000) + "|" + blurRadius;
                lock (BrushCacheLock)
                {
                    if (CachedBackgroundBrush != null &&
                        string.Equals(CachedBackgroundKey, cacheKey, StringComparison.Ordinal))
                    {
                        brush = CachedBackgroundBrush;
                        return true;
                    }
                }

                // 以图片笔刷与黑色底层混合实现变暗，不重新解码图片。
                ImageSource source = GetOrCreateImageSource(name, blurRadius);
                var created = new ImageBrush
                {
                    ImageSource = source,
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center,
                    Opacity = brightness
                };
                lock (BrushCacheLock)
                {
                    CachedBackgroundBrush = created;
                    CachedBackgroundKey = cacheKey;
                }
                brush = created;
                return true;
            }
            catch
            {
                brush = null;
            }

            return false;
        }

        /// <summary>
        /// Classic sidebar material is available to the MDL2 desktop presentation.
        /// Older desktop systems can use an app-local compatibility texture.
        /// </summary>
        public static bool IsSidebarAcrylicSupported =>
            UiStyleService.IsMdl2 && DeviceCompatibilityService.UseDesktopWinUi &&
            !DeviceCompatibilityService.IsWindowsMobile &&
            MaterialEffectService.IsKindSupported("acrylic");

        public static bool IsSidebarMaterialSupported =>
            MaterialEffectService.IsKindSupported(ServerConfig.GetMaterialKind(true));

        public static void SetSidebarAcrylicTransparency(double transparency)
        {
            if (!IsSidebarAcrylicSupported)
                return;

            ServerConfig.SetSidebarAcrylicTransparency(transparency);
            try
            {
                foreach (CoreApplicationView view in CoreApplication.Views)
                {
                    var dispatcher = view.Dispatcher;
                    if (dispatcher.HasThreadAccess)
                        RefreshSidebarAcrylicSurfacesForCurrentWindow();
                    else
                        _ = dispatcher.RunAsync(CoreDispatcherPriority.Low,
                            () => RefreshSidebarAcrylicSurfacesForCurrentWindow());
                }
            }
            catch
            {
                RefreshSidebarAcrylicSurfacesForCurrentWindow();
            }
        }

        private static void RefreshSidebarAcrylicSurfacesForCurrentWindow()
        {
            if (!ServerConfig.GetSidebarAcrylicEnabled() ||
                (IsCustomActive() && ShouldShowBackgroundInSidebar()))
                return;

            var root = Window.Current?.Content as DependencyObject;
            if (root == null)
                return;

            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                DependencyObject element = stack.Pop();
                if (element is FrameworkElement surface && IsSidebarSurface(surface))
                {
                    ApplySidebarSurface(surface);
                }

                try
                {
                    int childCount = VisualTreeHelper.GetChildrenCount(element);
                    for (int index = 0; index < childCount; index++)
                        stack.Push(VisualTreeHelper.GetChild(element, index));
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// 主题页面背景笔刷。用于回退“捕获到的原始背景其实是旧图片笔刷”的场景，
        /// 避免换图后还原出旧图（残影）。
        /// </summary>
        public static Brush GetThemePageBrush()
        {
            try
            {
                return Application.Current.Resources["ApplicationPageBackgroundThemeBrush"] as Brush;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>图片背景是否在侧边栏显示。</summary>
        public static bool ShouldShowBackgroundInSidebar()
        {
            return ServerConfig.GetBackgroundShowInSidebar();
        }

        /// <summary>图片背景是否在标题栏（顶栏）显示。</summary>
        public static bool ShouldShowBackgroundInTitleBar()
        {
            return ServerConfig.GetBackgroundShowInTitleBar();
        }

        /// <summary>
        /// 给定头栏元素是否应透出自定义图片背景：侧边栏/标题栏遵循各自开关，
        /// 其余头栏（输入栏、设置页顶部条等）默认透出。
        /// </summary>
        public static bool ShouldShowBackgroundInHeader(FrameworkElement element)
        {
            if (IsSidebarSurface(element))
                return ShouldShowBackgroundInSidebar();
            if (IsTitleBarSurface(element))
                return ShouldShowBackgroundInTitleBar();
            return true;
        }

        /// <summary>注册侧边栏表面（侧边栏面板与底部用户栏）。Windows 11 的材质由云母服务应用，这里只登记元素供其识别显示开关。</summary>
        public static void RegisterSidebarSurface(FrameworkElement element)
        {
            if (element == null)
                return;

            try
            {
                bool shouldSubscribe;
                lock (StateLock)
                    shouldSubscribe = TryObserveLocked(ObservedSidebarSurfaces, element);

                OriginalSidebarBackgrounds.GetValue(element, key => CaptureSurfaceBackground(key, true));

                if (shouldSubscribe && ApiInformation.IsEventPresent("Windows.UI.Xaml.FrameworkElement", "ActualThemeChanged"))
                    element.ActualThemeChanged += SidebarSurface_ActualThemeChanged;

                ApplySidebarSurface(element);
            }
            catch
            {
            }
        }

        /// <summary>注册标题栏（顶栏）表面，供云母/背景服务按“标题栏显示背景图片”开关处理。</summary>
        public static void RegisterTitleBarSurface(FrameworkElement element)
        {
            if (element == null)
                return;

            try
            {
                bool shouldSubscribe;
                lock (StateLock)
                    shouldSubscribe = TryObserveLocked(ObservedTitleBarSurfaces, element);

                OriginalTitleBarBackgrounds.GetValue(element, key => CaptureSurfaceBackground(key, true));

                if (shouldSubscribe && ApiInformation.IsEventPresent("Windows.UI.Xaml.FrameworkElement", "ActualThemeChanged"))
                    element.ActualThemeChanged += TitleBarSurface_ActualThemeChanged;

                ApplyTitleBarSurface(element);
            }
            catch
            {
            }
        }

        public static void Initialize(Frame rootFrame)
        {
            try
            {
                if (rootFrame == null)
                    return;

                var window = Window.Current;
                if (window == null || ObserveWindow(window).Closed) return;
                MaterialEffectService.InitializeWindow();
                ObserveFrame(rootFrame);
                _ = PreloadCurrentImageAsync();
                RefreshAll();
            }
            catch
            {
            }
        }

        /// <summary>启动时预解码已配置的背景图，避免首帧/首轮刷新出现纯色空窗。</summary>
        private static async Task PreloadCurrentImageAsync()
        {
            try
            {
                if (!IsCustomActive())
                    return;

                string name = GetImageFileName();
                if (string.IsNullOrWhiteSpace(name))
                    return;

                StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync(name);
                await PreloadImageSourceAsync(file);
                ScheduleRefresh();
                // 清理历史残留（上次删除失败或旧版本遗留的图片文件）。
                _ = DeleteOldImageFilesLaterAsync(ApplicationData.Current.LocalFolder, name);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 仅刷新给定子树中的头栏/侧边栏/标题栏材质。低版本没有材质服务时，
        /// 视觉服务刷新局部元素（如聊天空态遮罩）会走这里，避免固定纯色盖住图片。
        /// </summary>
        public static void RefreshHeaderSurfaces(DependencyObject root)
        {
            if (root == null)
                return;

            try
            {
                if (root is FrameworkElement element && IsHeaderSurface(element))
                    ApplyHeaderOrSidebarSurface(element);

                ApplyHeaderSurfacesInSubtree(root);
            }
            catch
            {
            }
        }

        /// <summary>重新应用到当前窗口的所有页面（设置变更或主题/页面刷新后调用）。</summary>
        public static void RefreshAll()
        {
            try
            {
                var window = Window.Current;
                if (window == null || ObserveWindow(window).Closed) return;
                var content = window.Content as DependencyObject;
                if (content == null)
                    return;

                var pages = new List<Page>();
                var stack = new Stack<DependencyObject>();
                stack.Push(content);
                while (stack.Count > 0)
                {
                    DependencyObject element = stack.Pop();
                    // 单个元素异常不能中断整次刷新，否则后面的页面会保留旧图片（残影）。
                    try
                    {
                        if (element is Page page)
                            pages.Add(page);
                        if (element is FrameworkElement header && IsHeaderSurface(header))
                            ApplyHeaderOrSidebarSurface(header);
                        if (element is Frame frame)
                            ObserveFrame(frame);
                    }
                    catch
                    {
                    }

                    try
                    {
                        int childCount = VisualTreeHelper.GetChildrenCount(element);
                        for (int index = 0; index < childCount; index++)
                            stack.Push(VisualTreeHelper.GetChild(element, index));
                    }
                    catch
                    {
                    }
                }

                foreach (Page page in pages)
                {
                    try
                    {
                        ObservePage(page);
                    }
                    catch
                    {
                    }
                }

                // 无云母系统：半透明图片下面垫主题色，避免透出黑底。
                ApplyWindowBaseBackground();

                // Mica 系统由视觉服务统一重刷，避免还原时留下普通主题色块。
                if (Windows11VisualStyleService.IsSupported)
                    Windows11VisualStyleService.Refresh();
            }
            catch
            {
            }
        }

        public static void RefreshForSystemEffectsChange()
        {
            RefreshAll();
            // A high-contrast startup may have skipped decoding this view's saved blur.
            if (UiStyleService.IsMdl2 && IsCustomActive())
                _ = RefreshViewBackgroundAsync();
        }

        // 云同步预留：序列化本机背景设置供未来同步服务使用。
        public static string ExportToSyncJson()
        {
            return JsonConvert.SerializeObject(new BackgroundSyncPayload
            {
                Mode = GetMode(),
                Brightness = GetBrightness(),
                BlurRadius = GetBackgroundBlurRadius(),
                ImageFileName = HasImage() ? GetImageFileName() : null
            });
        }

        // 云同步预留：远端拉取后写入本机；图片文件需要同步层另行传输。
        public static bool TryImportFromSyncJson(string json)
        {
            try
            {
                var payload = JsonConvert.DeserializeObject<BackgroundSyncPayload>(json);
                if (payload == null || string.IsNullOrWhiteSpace(payload.Mode))
                    return false;

                SaveString(ModeKey, NormalizeMode(payload.Mode));
                ApplicationData.Current.LocalSettings.Values[BrightnessKey] = ClampBrightness(payload.Brightness);
                ApplicationData.Current.LocalSettings.Values[BlurRadiusKey] = ClampBlurRadius(payload.BlurRadius);
                if (string.IsNullOrWhiteSpace(payload.ImageFileName))
                    SaveString(ImageKey, null);
                ClearBlurImageCache();
                if (IsCustomActive())
                    _ = PreloadCurrentImageAsync();
                RaiseChanged();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ObserveFrame(Frame frame)
        {
            bool shouldSubscribe;
            lock (StateLock)
                shouldSubscribe = TryObserveLocked(ObservedFrames, frame);

            if (shouldSubscribe)
            {
                frame.Navigated += Frame_Navigated;
                // 主题切换后重新校正图片背景亮度的混合底色。
                if (ApiInformation.IsEventPresent("Windows.UI.Xaml.FrameworkElement", "ActualThemeChanged"))
                    frame.ActualThemeChanged += Frame_ActualThemeChanged;
            }

            if (frame.Content is Page page)
                ObservePage(page);
        }

        private static void Frame_ActualThemeChanged(FrameworkElement sender, object args)
        {
            ApplyWindowBaseBackground();
        }

        /// <summary>
        /// 以黑色作为图片背景的混合底色，使降低图片笔刷不透明度表现为降低亮度。
        /// </summary>
        private static void ApplyWindowBaseBackground()
        {
            try
            {
                if (!(Window.Current?.Content is Frame rootFrame))
                    return;

                // The material service owns the root while Mica is active; never clear it
                // during a nested-page/background refresh. Image brightness still owns its base.
                if (Windows11VisualStyleService.OwnsWindowBackground)
                    return;

                if (!IsCustomActive())
                {
                    if (rootFrame.Background != null)
                        rootFrame.Background = null;
                    return;
                }

                if (!ReferenceEquals(rootFrame.Background, BrightnessBaseBrush))
                    rootFrame.Background = BrightnessBaseBrush;
            }
            catch
            {
            }
        }

        private static void Frame_Navigated(object sender, NavigationEventArgs e)
        {
            if (e.Content is Page page)
                ObservePage(page);

            ScheduleRefresh();
        }

        private static void ObservePage(Page page)
        {
            bool shouldSubscribe;
            lock (StateLock)
                shouldSubscribe = TryObserveLocked(ObservedPages, page);

            OriginalBackgrounds.GetValue(page, key =>
            {
                bool nativeStyle = PrepareMdl2Background(key, "Mdl2PageSurfaceStyle");
                return new PageBackgroundState { Background = key.Background, NativeStyle = nativeStyle };
            });
            ApplyPageBackground(page);

            if (shouldSubscribe)
                page.Loaded += Page_Loaded;
        }

        private static void Page_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is Page page)
            {
                ApplyPageBackground(page);
                ApplyHeaderSurfacesInSubtree(page);
            }
        }

        /// <summary>
        /// 顶栏/侧边栏/输入栏等固定色带（Tag=PageHeaderSurface）在自定义背景下透明，
        /// 让图片铺满整个窗口，避免窗口边缘出现固定色带（黑边）。
        /// </summary>
        private static void ApplyHeaderSurfacesInSubtree(DependencyObject root)
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                DependencyObject element = stack.Pop();
                try
                {
                    if (element is FrameworkElement header && IsHeaderSurface(header))
                        ApplyHeaderOrSidebarSurface(header);
                    else if (!Windows11VisualStyleService.IsSupported && element is Border overlay &&
                        overlay.Tag as string == "SidebarOverlaySurface")
                        ApplySidebarOverlayBackground(overlay);
                    if (element is Frame frame)
                        ObserveFrame(frame);
                }
                catch
                {
                }

                try
                {
                    int childCount = VisualTreeHelper.GetChildrenCount(element);
                    for (int index = 0; index < childCount; index++)
                        stack.Push(VisualTreeHelper.GetChild(element, index));
                }
                catch
                {
                }
            }
        }

        private static bool IsHeaderSurface(FrameworkElement element)
        {
            return element.Tag is string tag && string.Equals(tag, PageHeaderSurfaceTag, StringComparison.Ordinal);
        }

        private static void ApplyHeaderOrSidebarSurface(FrameworkElement element)
        {
            if (IsSidebarSurface(element))
                ApplySidebarSurface(element);
            else if (IsTitleBarSurface(element))
                ApplyTitleBarSurface(element);
            else
                ApplyHeaderSurface(element);
        }

        /// <summary>元素是否注册为侧边栏表面（云母服务据此应用“侧边栏”显示开关）。</summary>
        public static bool IsSidebarSurface(FrameworkElement element)
        {
            if (element == null)
                return false;
            lock (StateLock)
                return ObservedSidebarSurfaces.TryGetValue(element, out object _);
        }

        /// <summary>元素是否注册为标题栏表面（云母服务据此应用“标题栏”显示开关）。</summary>
        public static bool IsTitleBarSurface(FrameworkElement element)
        {
            if (element == null)
                return false;
            lock (StateLock)
                return ObservedTitleBarSurfaces.TryGetValue(element, out object _);
        }

        public static void ApplySidebarOverlayBackground(Border surface)
        {
            if (surface == null || surface.Visibility != Visibility.Visible) return;
            Brush image = null;
            bool showImage = IsCustomActive() && ShouldShowBackgroundInSidebar() && TryGetBrush(out image);
            // An opaque image base keeps brightness from blending with the conversation behind the drawer.
            SetElementBackgroundIfChanged(surface, showImage ? BrightnessBaseBrush :
                IsSidebarMaterialSupported && MaterialEffectService.IsEnabledFor(true) &&
                    (MaterialEffectService.ShouldOverrideNativeSurfaceFor(true) || ServerConfig.GetSidebarAcrylicEnabled())
                    ? MaterialEffectService.CreateSidebarBrush(ThemeCompatibilityService.GetElementTheme(surface), 1 - ServerConfig.GetSidebarAcrylicTransparency())
                    : UiStyleService.IsMdl2 ? GetThemePageBrush() : GetOpaqueSurfaceBrush(surface));
            if (surface.Child is Border imageSurface)
                SetElementBackgroundIfChanged(imageSurface, showImage ? image : TransparentHeaderBrush);
        }

        /// <summary>
        /// 侧边栏材质优先级：自定义图片背景（透明铺满，受“侧边栏”开关控制）＞ 亚克力透明效果 ＞ 常规不透明。
        /// 两种界面风格均由此方法绘制侧边栏，使用独立材质参数。
        /// </summary>
        public static void ApplySidebarSurface(FrameworkElement element)
        {
            var state = OriginalSidebarBackgrounds.GetValue(element, key => CaptureSurfaceBackground(key, true));

            if (IsCustomActive() && ShouldShowBackgroundInSidebar())
            {
                SetElementBackgroundIfChanged(element, TransparentHeaderBrush);
                state.Applied = true;
                return;
            }

            if (IsSidebarMaterialSupported && MaterialEffectService.IsEnabledFor(true) &&
                (MaterialEffectService.ShouldOverrideNativeSurfaceFor(true) || ServerConfig.GetSidebarAcrylicEnabled()))
            {
                SetElementBackgroundIfChanged(element, MaterialEffectService.CreateSidebarBrush(ThemeCompatibilityService.GetElementTheme(element), 1 - ServerConfig.GetSidebarAcrylicTransparency()));
                state.Applied = true;
                return;
            }

            if (!UiStyleService.IsMdl2)
                SetElementBackgroundIfChanged(element, GetOpaqueSurfaceBrush(element));
            else if (state.Applied)
                RestoreSurfaceBackground(element, state);
            state.Applied = false;
        }

        [ThreadStatic] private static Brush _opaqueDarkSurface;
        [ThreadStatic] private static Brush _opaqueLightSurface;

        private static Brush GetOpaqueSurfaceBrush(FrameworkElement element)
        {
            if (MaterialEffectService.IsHighContrastActive()) return GetThemePageBrush();
            if (ThemeCompatibilityService.GetElementTheme(element) == ElementTheme.Dark)
                return _opaqueDarkSurface ?? (_opaqueDarkSurface = new SolidColorBrush(Color.FromArgb(255, 32, 32, 32)));
            return _opaqueLightSurface ?? (_opaqueLightSurface = new SolidColorBrush(Color.FromArgb(255, 243, 243, 243)));
        }

        public static void PrepareSidebarSurfaces(FrameworkElement panel, FrameworkElement footer, Border backdrop)
        {
            // Gesture startup touches only three known surfaces, never the session/control tree.
            ApplySidebarSurface(panel);
            ApplySidebarSurface(footer);
            if (Windows11VisualStyleService.IsSupported)
                Windows11VisualStyleService.RefreshElement(backdrop);
            else ApplySidebarOverlayBackground(backdrop);
        }

        private static void SidebarSurface_ActualThemeChanged(FrameworkElement sender, object args)
        {
            ApplySidebarSurface(sender);
        }

        /// <summary>
        /// 标题栏仅在“标题栏”开关开启时透出图片背景；关闭时恢复注册前的材质。
        /// Windows 11 由云母服务按同一开关处理。
        /// </summary>
        private static void ApplyTitleBarSurface(FrameworkElement element)
        {
            if (Windows11VisualStyleService.IsSupported)
                return;

            var state = OriginalTitleBarBackgrounds.GetValue(element, key => CaptureSurfaceBackground(key, true));

            if (IsCustomActive() && ShouldShowBackgroundInTitleBar())
            {
                SetElementBackgroundIfChanged(element, TransparentHeaderBrush);
                state.Applied = true;
                return;
            }

            if (MaterialEffectService.IsSupported && MaterialEffectService.IsEnabled)
            {
                SetElementBackgroundIfChanged(element, MaterialEffectService.CreateWindowBrush(ThemeCompatibilityService.GetElementTheme(element), ThemeCompatibilityService.GetElementTheme(element) == ElementTheme.Dark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243), .68));
                state.Applied = true;
                return;
            }

            if (state.Applied)
            {
                RestoreSurfaceBackground(element, state);
                state.Applied = false;
            }
        }

        private static void TitleBarSurface_ActualThemeChanged(FrameworkElement sender, object args)
        {
            ApplyTitleBarSurface(sender);
        }

        /// <summary>避免在同一种共享笔刷上反复赋值（亚克力/透明笔刷是缓存实例）。</summary>
        private static void SetElementBackgroundIfChanged(FrameworkElement element, Brush brush)
        {
            if (!ReferenceEquals(GetElementBackground(element), brush))
                SetElementBackground(element, brush);
        }

        private static void ApplyHeaderSurface(FrameworkElement header)
        {
            // Windows 11 的页面/头栏材质（含自定义图片透明与“显示区域”开关）统一由云母视觉服务负责，
            // 两个服务同时写同一个背景会互相覆盖，造成概率性的纯色/残影。
            if (Windows11VisualStyleService.IsSupported)
                return;

            var state = OriginalHeaderBackgrounds.GetValue(header, key => CaptureSurfaceBackground(key, false));

            if (IsCustomActive())
            {
                // 导航或主题刷新可能重设背景，因此每次都校正为透明。
                SetElementBackgroundIfChanged(header, TransparentHeaderBrush);
                state.Applied = true;
                return;
            }

            if (MaterialEffectService.IsSupported && MaterialEffectService.IsEnabled)
            {
                SetElementBackgroundIfChanged(header, MaterialEffectService.CreateWindowBrush(ThemeCompatibilityService.GetElementTheme(header), ThemeCompatibilityService.GetElementTheme(header) == ElementTheme.Dark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243), .68));
                state.Applied = true;
                return;
            }

            if (!UiStyleService.IsMdl2)
                SetElementBackgroundIfChanged(header, GetOpaqueSurfaceBrush(header));
            else if (state.Applied)
                RestoreSurfaceBackground(header, state);
            state.Applied = false;
        }

        private static HeaderBackgroundState CaptureSurfaceBackground(FrameworkElement element, bool navigation)
        {
            string styleKey = element is Border
                ? (navigation ? "Mdl2NavigationBorderStyle" : "Mdl2HeaderBorderStyle")
                : (navigation ? "Mdl2NavigationGridStyle" : "Mdl2HeaderGridStyle");
            bool nativeStyle = (element is Border || element is Panel) && PrepareMdl2Background(element, styleKey);
            return new HeaderBackgroundState { Background = GetElementBackground(element), NativeStyle = nativeStyle };
        }

        private static bool PrepareMdl2Background(FrameworkElement element, string styleKey)
        {
            if (!UiStyleService.IsMdl2) return false;
            object value = null;
            if (!(Application.Current?.Resources.TryGetValue(styleKey, out value) ?? false) || !(value is Style style)) return false;
            // Style-owned ThemeResource setters survive material/image opt-out and later theme changes.
            element.Style = style;
            ClearSurfaceBackground(element);
            return true;
        }

        private static void ClearSurfaceBackground(FrameworkElement element)
        {
            if (element is Border) element.ClearValue(Border.BackgroundProperty);
            else if (element is Panel) element.ClearValue(Panel.BackgroundProperty);
            else if (element is Page) element.ClearValue(Control.BackgroundProperty);
        }

        private static void RestoreSurfaceBackground(FrameworkElement element, HeaderBackgroundState state)
        {
            if (state.NativeStyle) ClearSurfaceBackground(element);
            else SetElementBackground(element, state.Background);
        }

        private static Brush GetElementBackground(FrameworkElement element)
        {
            var border = element as Border;
            if (border != null)
                return border.Background;
            var panel = element as Panel;
            return panel?.Background;
        }

        private static void SetElementBackground(FrameworkElement element, Brush brush)
        {
            var border = element as Border;
            if (border != null)
            {
                border.Background = brush;
                return;
            }

            var panel = element as Panel;
            if (panel != null)
                panel.Background = brush;
        }

        private static void ApplyPageBackground(Page page)
        {
            PageBackgroundState state;
            if (!OriginalBackgrounds.TryGetValue(page, out state))
                return;

            // Windows 11 的页面背景（自定义图片、云母、主题还原）统一由视觉服务负责，
            // 避免两个服务抢写造成概率性的纯色覆盖或旧图残影。
            if (Windows11VisualStyleService.IsSupported)
            {
                state.Applied = false;
                return;
            }

            if (TryGetBrush(out Brush brush))
            {
                page.Background = IsRootPage(page) ? brush : TransparentBrush;
                state.Applied = true;
                return;
            }

            if (MaterialEffectService.IsEnabled && MaterialEffectService.ShouldOverrideNativeSurface)
            {
                var theme = ThemeCompatibilityService.GetElementTheme(page);
                page.Background = IsRootPage(page)
                    ? MaterialEffectService.CreateWindowBrush(theme, theme == ElementTheme.Dark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243), .68)
                    : TransparentBrush;
                state.Applied = true;
                return;
            }

            if (state.Applied)
            {
                if (state.NativeStyle)
                {
                    ClearSurfaceBackground(page);
                    state.Applied = false;
                    return;
                }
                // 捕获到的原始背景不应是旧图片笔刷，否则还原时会出现上一张图的残影。
                Brush restore = state.Background is ImageBrush
                    ? GetThemePageBrush() ?? state.Background
                    : state.Background;
                page.Background = restore;
                state.Applied = false;
            }
        }

        // A weak-key state outlives individual requests, including an idle window close.
        private static WindowLifecycleState ObserveWindow(Window window)
        {
            return WindowLifecycles.GetValue(window, key =>
            {
                var state = new WindowLifecycleState();
                var dispatcher = key.Dispatcher;
                WindowClosedEventHandler onClosed = null;
                onClosed = (sender, args) =>
                {
                    state.Closed = true;
                    lock (StateLock) ScheduledRefreshes.Remove(dispatcher);
                    key.Closed -= onClosed;
                };
                key.Closed += onClosed;
                return state;
            });
        }

        private sealed class WindowLifecycleState
        {
            public bool Closed;
        }

        private static void ScheduleRefresh()
        {
            // Capture the view as well as the dispatcher: a late callback must not repaint a replacement window.
            var window = Window.Current;
            var dispatcher = window?.Dispatcher;
            if (dispatcher == null || ObserveWindow(window).Closed) return;
            lock (StateLock)
            {
                if (!ScheduledRefreshes.Add(dispatcher)) return;
            }
            _ = DispatchScheduledRefreshAsync(window, dispatcher);
        }

        private static async Task DispatchScheduledRefreshAsync(Window window, CoreDispatcher dispatcher)
        {
            var state = ObserveWindow(window);
            bool callbackRan = false;
            try
            {
                await dispatcher.TryRunAsync(CoreDispatcherPriority.Low, () =>
                {
                    callbackRan = true;
                    lock (StateLock) ScheduledRefreshes.Remove(dispatcher);
                    if (!state.Closed && ReferenceEquals(Window.Current, window)) RefreshAll();
                });
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[Background] Paint dispatch unavailable: " + error.GetType().Name);
            }
            finally
            {
                // A successful callback already released its reservation; it may have queued newer work.
                if (!callbackRan) lock (StateLock) ScheduledRefreshes.Remove(dispatcher);
            }
        }

        private static void RaiseChanged()
        {
            Changed?.Invoke(null, EventArgs.Empty);
            RefreshAllWindows();
        }

        /// <summary>
        /// 背景设置变化时刷新所有窗口（主窗口、小窗口等）。
        /// 只刷新 Window.Current 会让其他窗口停留在旧图片/旧不透明度，看起来像残影。
        /// </summary>
        [ThreadStatic]
        private static bool ViewCacheRefreshRunning;
        [ThreadStatic]
        private static bool ViewCacheRefreshRequested;

        private static bool IsCurrentViewImage(string name, int radius)
        {
            return IsCustomActive() &&
                string.Equals(GetImageFileName(), name, StringComparison.OrdinalIgnoreCase) &&
                GetBackgroundBlurRadius() == radius;
        }

        // Each dispatcher owns its XAML image caches. A broadcast must prepare that
        // view's bitmap, not merely repaint using another view's completed work.
        private static async Task RefreshViewBackgroundAsync()
        {
            ViewCacheRefreshRequested = true;
            if (ViewCacheRefreshRunning) return;
            var window = Window.Current;
            if (window == null)
            {
                ViewCacheRefreshRequested = false;
                return;
            }
            ViewCacheRefreshRunning = true;
            try
            {
                var state = ObserveWindow(window);
                if (state.Closed) return;
                while (ViewCacheRefreshRequested && !state.Closed && ReferenceEquals(Window.Current, window))
                {
                    ViewCacheRefreshRequested = false;
                    string name = GetImageFileName();
                    int radius = GetBackgroundBlurRadius();
                    try
                    {
                        if (radius > 0 && IsCurrentViewImage(name, radius))
                        {
                            StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync(name);
                            if (state.Closed || !ReferenceEquals(Window.Current, window)) return;
                            if (!IsCurrentViewImage(name, radius))
                            {
                                ViewCacheRefreshRequested = true;
                                continue;
                            }
                            await EnsureBlurredImageSourceAsync(file, radius,
                                () => !state.Closed && ReferenceEquals(Window.Current, window) && IsCurrentViewImage(name, radius));
                            if (state.Closed || !ReferenceEquals(Window.Current, window)) return;
                            if (!IsCurrentViewImage(name, radius))
                            {
                                ViewCacheRefreshRequested = true;
                                continue;
                            }
                        }
                    }
                    catch (Exception error)
                    {
                        // Removed images/closing views must not produce async-void errors
                        // or an immediate retry loop. A later change can retry preparation.
                        System.Diagnostics.Debug.WriteLine("[Background] View preparation skipped: " + error.GetType().Name);
                    }
                    if (state.Closed || !ReferenceEquals(Window.Current, window)) return;
                    lock (BrushCacheLock)
                    {
                        CachedBackgroundBrush = null;
                        CachedBackgroundKey = null;
                    }
                    ScheduleRefresh();
                }
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[Background] View refresh unavailable: " + error.GetType().Name);
            }
            finally
            {
                ViewCacheRefreshRunning = false;
                ViewCacheRefreshRequested = false;
            }
        }

        private static async Task DispatchViewBackgroundRefreshAsync(CoreDispatcher dispatcher)
        {
            try
            {
                if (dispatcher.HasThreadAccess)
                    await RefreshViewBackgroundAsync();
                else
                    await dispatcher.TryRunAsync(CoreDispatcherPriority.Low, () => { _ = RefreshViewBackgroundAsync(); });
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[Background] View dispatch unavailable: " + error.GetType().Name);
            }
        }

        private static void RefreshAllWindows()
        {
            try
            {
                foreach (CoreApplicationView view in CoreApplication.Views)
                    _ = DispatchViewBackgroundRefreshAsync(view.Dispatcher);
            }
            catch
            {
                _ = RefreshViewBackgroundAsync();
            }
        }

        private static async Task DeleteOldImageFilesLaterAsync(StorageFolder folder, string keepName)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(400 * (attempt + 1));
                // Serialize with copy/preload/publication so an older cleanup cannot delete a staged image.
                await ImageUpdateGate.WaitAsync();
                try
                {
                    if (!string.Equals(GetImageFileName(), keepName, StringComparison.OrdinalIgnoreCase)) return;
                    await DeleteImageFilesAsync(folder, keepName);
                    return;
                }
                catch
                {
                    // 文件仍被旧图源占用，稍后重试。
                }
                finally { ImageUpdateGate.Release(); }
            }
        }

        private static async Task DeleteImageFilesAsync(StorageFolder folder, string keepName = null)
        {
            foreach (StorageFile existing in await folder.GetFilesAsync())
            {
                if (existing.Name != keepName && existing.Name.StartsWith(ImageFileStem + ".", StringComparison.OrdinalIgnoreCase))
                    await existing.DeleteAsync();
            }
        }

        private static bool TryObserveLocked<T>(ConditionalWeakTable<T, object> table, T value) where T : class
        {
            if (table.TryGetValue(value, out object _))
                return false;

            table.Add(value, new object());
            return true;
        }

        private static string NormalizeMode(string mode)
        {
            if (string.Equals(mode, ModeImage, StringComparison.OrdinalIgnoreCase))
                return ModeImage;
            return ModeDefault;
        }

        private static double ClampBrightness(double brightness)
        {
            if (double.IsNaN(brightness))
                return 1;
            if (brightness < 0)
                return 0;
            return brightness > 1 ? 1 : brightness;
        }

        private static int ClampBlurRadius(int blurRadius)
        {
            return Math.Max(0, Math.Min(MaximumBackgroundBlurRadius, blurRadius));
        }

        private static string ReadString(string key, string fallback)
        {
            try
            {
                return ApplicationData.Current.LocalSettings.Values[key] as string ?? fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static void SaveString(string key, string value)
        {
            try
            {
                if (value == null)
                    ApplicationData.Current.LocalSettings.Values.Remove(key);
                else
                    ApplicationData.Current.LocalSettings.Values[key] = value;
            }
            catch
            {
            }
        }

        private sealed class PageBackgroundState
        {
            public Brush Background { get; set; }
            public bool Applied { get; set; }
            public bool NativeStyle { get; set; }
        }

        private sealed class HeaderBackgroundState
        {
            public Brush Background { get; set; }
            public bool Applied { get; set; }
            public bool NativeStyle { get; set; }
        }

        private sealed class BackgroundSyncPayload
        {
            [JsonProperty("mode")]
            public string Mode { get; set; }

            [JsonProperty("brightness")]
            public double Brightness { get; set; }

            [JsonProperty("blurRadius")]
            public int BlurRadius { get; set; }

            [JsonProperty("imageFileName")]
            public string ImageFileName { get; set; }
        }

        private sealed class DecodedImagePixels
        {
            public byte[] Pixels { get; set; }
            public uint Width { get; set; }
            public uint Height { get; set; }
        }
    }
}
