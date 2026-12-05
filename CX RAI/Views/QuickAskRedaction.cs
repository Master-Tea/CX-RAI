using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using CX_RAI.Services;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;

namespace CX_RAI.Views
{
    internal static class QuickAskRedaction
    {
        internal static void Add(StackPanel options, SharedFileChatRequest draft, TextBlock status)
        {
            var load = new Button { Content = "选择图片" }; options.Children.Add(load);
            var layer = new Canvas { Background = new SolidColorBrush(Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Left };
            options.Children.Add(layer);
            var undo = new Button { Content = "撤销遮挡" }; options.Children.Add(undo);
            var save = new Button { Content = "另存压平的 PNG", IsEnabled = false }; options.Children.Add(save);
            var marks = new List<Rect>(); byte[] pixels = null; int width = 0, height = 0; double scale = 1; Point? start = null;
            Action<Rect> mark = rect =>
            {
                if (rect.Width < 1 || rect.Height < 1) return;
                marks.Add(rect); var box = new Rectangle { Fill = new SolidColorBrush(Colors.Black), Width = rect.Width * scale, Height = rect.Height * scale, IsHitTestVisible = false };
                Canvas.SetLeft(box, rect.X * scale); Canvas.SetTop(box, rect.Y * scale); layer.Children.Add(box); save.IsEnabled = true;
            };
            layer.PointerPressed += (sender, args) => { if (pixels == null) return; start = args.GetCurrentPoint(layer).Position; layer.CapturePointer(args.Pointer); };
            layer.PointerReleased += (sender, args) =>
            {
                if (!start.HasValue) return; var end = args.GetCurrentPoint(layer).Position; var point = start.Value; start = null; layer.ReleasePointerCapture(args.Pointer);
                double left = Math.Max(0, Math.Min(point.X, end.X) / scale), top = Math.Max(0, Math.Min(point.Y, end.Y) / scale);
                mark(new Rect(left, top, Math.Max(0, Math.Min(width, Math.Max(point.X, end.X) / scale) - left), Math.Max(0, Math.Min(height, Math.Max(point.Y, end.Y) / scale) - top)));
            };
            layer.PointerCaptureLost += (sender, args) => start = null;
            undo.Click += (sender, args) => { if (marks.Count == 0) return; marks.RemoveAt(marks.Count - 1); layer.Children.RemoveAt(layer.Children.Count - 1); save.IsEnabled = marks.Count > 0; };
            load.Click += async (sender, args) =>
            {
                load.IsEnabled = false;
                try
                {
                    var picker = new FileOpenPicker(); foreach (string type in new[] { ".png", ".jpg", ".jpeg", ".bmp" }) picker.FileTypeFilter.Add(type);
                    var file = await picker.PickSingleFileAsync(); if (file == null) return;
                    using (var stream = await file.OpenReadAsync())
                    {
                        var decoder = await BitmapDecoder.CreateAsync(stream);
                        if ((long)decoder.OrientedPixelWidth * decoder.OrientedPixelHeight > 16000000) throw new InvalidDataException("图片超过 1600 万像素。");
                        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
                        width = (int)decoder.OrientedPixelWidth; height = (int)decoder.OrientedPixelHeight; pixels = data.DetachPixelData();
                    }
                    scale = Math.Min(1, Math.Min(280d / width, 240d / height)); layer.Width = width * scale; layer.Height = height * scale;
                    var image = new WriteableBitmap(width, height); using (var target = image.PixelBuffer.AsStream()) await target.WriteAsync(pixels, 0, pixels.Length); image.Invalidate();
                    marks.Clear(); layer.Children.Clear(); save.IsEnabled = false;
                    layer.Children.Add(new Image { Width = layer.Width, Height = layer.Height, Source = image, Stretch = Stretch.Fill, IsHitTestVisible = false });
                    status.Text = "请核对遮挡范围，可在图片上拖动补选。";
                    var ocr = OcrEngine.TryCreateFromUserProfileLanguages();
                    if (ocr != null && width <= OcrEngine.MaxImageDimension && height <= OcrEngine.MaxImageDimension)
                    using (var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied))
                    {
                        var result = await ocr.RecognizeAsync(bitmap);
                        foreach (var line in result.Lines.Where(line => Regex.IsMatch(line.Text.Replace(" ", ""), @"1[3-9]\d{9}|地址|收件人|电话|Address|Phone", RegexOptions.IgnoreCase)))
                        {
                            var words = line.Words.Select(word => word.BoundingRect).ToList(); if (words.Count == 0) continue;
                            double left = words.Min(word => word.Left), top = words.Min(word => word.Top); mark(new Rect(left, top, words.Max(word => word.Right) - left, words.Max(word => word.Bottom) - top));
                        }
                    }
                }
                catch (Exception error) { status.Text = error.Message; } finally { load.IsEnabled = true; }
            };
            save.Click += async (sender, args) =>
            {
                try
                {
                    if (marks.Count == 0 || pixels == null) return;
                    var picker = new FolderPicker(); picker.FileTypeFilter.Add("*"); var folder = await picker.PickSingleFolderAsync(); if (folder == null) return;
                    var copy = (byte[])pixels.Clone(); foreach (var rect in marks) for (int row = Math.Max(0, (int)rect.Top); row < Math.Min(height, (int)Math.Ceiling(rect.Bottom)); row++) for (int col = Math.Max(0, (int)rect.Left); col < Math.Min(width, (int)Math.Ceiling(rect.Right)); col++) { int index = (row * width + col) * 4; copy[index] = copy[index + 1] = copy[index + 2] = 0; copy[index + 3] = 255; }
                    var output = await folder.CreateFileAsync("打码副本.png", CreationCollisionOption.GenerateUniqueName);
                    using (var stream = await output.OpenAsync(FileAccessMode.ReadWrite)) { var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream); encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, copy); await encoder.FlushAsync(); }
                    status.Text = output.Name + " 已保存。";
                }
                catch (Exception error) { status.Text = error.Message; }
            };
        }
    }
}
