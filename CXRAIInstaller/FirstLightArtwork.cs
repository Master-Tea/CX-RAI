using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CXRAIInstaller;

internal sealed class FirstLightArtwork : Control
{
    private readonly Bitmap _photo;
    private readonly Font _wordmark = new("Segoe UI Light", 69, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _caption = new("Microsoft YaHei UI", 16, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font _plate = new("Segoe UI Semibold", 12, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 24 };
    private readonly string _captionText;
    private bool _allowMotion;
    private float _pose, _from, _target;
    private long _startedAt;

    internal FirstLightArtwork(string caption)
    {
        _captionText = caption;
        using var stream = typeof(FirstLightArtwork).Assembly.GetManifestResourceStream("CXRAIInstaller.FirstLight.saturn.jpg")
            ?? throw new InvalidOperationException("程序中缺少初光主图。");
        using var image = Image.FromStream(stream);
        _photo = new Bitmap(image);
        DoubleBuffered = true;
        ResizeRedraw = true;
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = $"CX RAI · 初光 · {caption}";
        _animation.Tick += (_, _) =>
        {
            float time = Math.Min(1, (float)Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds / 900);
            float eased = time * time * (3 - 2 * time);
            _pose = _from + (_target - _from) * eased;
            if (time >= 1) _animation.Stop();
            Invalidate();
        };
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

    private const uint SpiGetClientAreaAnimation = 0x1042;

    internal static bool SystemAllowsMotion() => !SystemInformation.HighContrast &&
        SystemParametersInfo(SpiGetClientAreaAnimation, 0, out int enabled, 0) && enabled != 0;

    internal void SetMotionAllowed(bool allowed)
    {
        if (_allowMotion == allowed) return;
        _allowMotion = allowed;
        Settle();
    }

    private void Settle()
    {
        _animation.Stop();
        _pose = _allowMotion ? _target : 0;
        Invalidate();
    }

    internal void SetScene(float target, bool opening = false)
    {
        if (!opening && target == _target) return;
        _target = target;
        if (!_allowMotion || !Visible || !IsHandleCreated)
        {
            Settle();
            return;
        }
        _from = opening ? .48f : _pose;
        _pose = _from;
        _startedAt = Stopwatch.GetTimestamp();
        _animation.Start();
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) Settle();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        float dpi = DeviceDpi / 96f;
        float width = Width / dpi, height = Height / dpi;
        if (width < 1 || height < 1) return;
        graphics.ScaleTransform(dpi, dpi);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        bool contrast = SystemInformation.HighContrast;
        if (contrast) graphics.Clear(SystemColors.Window);
        else
        {
            float scale = Math.Max(width / _photo.Width, height / _photo.Height) * (1.018f + .12f * _pose);
            float imageWidth = _photo.Width * scale, imageHeight = _photo.Height * scale;
            graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            graphics.DrawImage(_photo, new RectangleF((width - imageWidth) * (.70f - .15f * _pose), (height - imageHeight) * (.37f + .015f * _pose),
                imageWidth, imageHeight), new RectangleF(0, 0, _photo.Width, _photo.Height), GraphicsUnit.Pixel);
        }

        using var white = new SolidBrush(contrast ? SystemColors.WindowText : Color.FromArgb(250, 249, 246));
        using var soft = new SolidBrush(contrast ? SystemColors.WindowText : Color.FromArgb(216, 214, 207));
        using var gold = new SolidBrush(contrast ? SystemColors.WindowText : Color.FromArgb(239, 201, 139));
        float margin = width < 650 ? 26 : 42;
        float plateY = height < 215 ? 15 : 28;
        float center = plateY + 8;
        graphics.FillPolygon(gold, new PointF[] { new(margin+6, center-7), new(margin+8, center-2), new(margin+13, center),
            new(margin+8, center+2), new(margin+6, center+7), new(margin+4, center+2), new(margin-1, center), new(margin+4, center-2) });
        graphics.DrawString("FIRST LIGHT", _plate, gold, margin + 21, plateY, StringFormat.GenericTypographic);

        float titleY = Math.Max(40, height * .46f - 42) - 3 * _pose;
        float titleX = margin - 2 * _pose;
        graphics.DrawString("CX RAI", _wordmark, white, titleX - 3, titleY, StringFormat.GenericTypographic);
        graphics.DrawString(_captionText, _caption, soft, titleX, titleY + 85, StringFormat.GenericTypographic);
        if (!contrast && width >= 620 && height >= 214)
        {
            const string plate = "FIG. 01   /   SATURN";
            float plateWidth = graphics.MeasureString(plate, _plate, PointF.Empty, StringFormat.GenericTypographic).Width;
            graphics.DrawString(plate, _plate, soft, width - margin - plateWidth, height - 35, StringFormat.GenericTypographic);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animation.Dispose();
            _photo.Dispose();
            _wordmark.Dispose();
            _caption.Dispose();
            _plate.Dispose();
        }
        base.Dispose(disposing);
    }
}
