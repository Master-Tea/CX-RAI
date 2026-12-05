using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms.Automation;

namespace CXRAIInstaller;

internal enum InstallStage { Payload, Prerequisites, Deploy, Verify, Desktop }

internal sealed class InstallerForm : Form
{
    private enum Page { Welcome, Working, Opening, Complete, Failed }

    private static readonly (string Title, string Hint, float Framing)[] Steps =
    {
        ("检查应用包", "正在检查内置应用包、签名证书和本机架构对应的依赖。", .60f),
        ("准备 Windows 环境", "正在检查运行中的客户端、签名证书和 Windows 旁加载权限。", .12f),
        ("部署 CX RAI", "Windows 正在部署应用包和所需依赖。此步骤可能需要一些时间。", 1f),
        ("校验应用注册", "正在核对应用标识与开始菜单入口。", .22f),
        ("设置桌面入口", "正在设置卸载入口和桌面快捷方式，并完成账户配置。", .72f)
    };

    private readonly string _verb;
    private readonly FirstLightArtwork _art;
    private readonly Label _eyebrow = new() { Name = "eyebrow", AutoEllipsis = true };
    private readonly Label _title = new() { Name = "heading", AutoEllipsis = true, LiveSetting = AutomationLiveSetting.Polite };
    private readonly Label _hint = new() { Name = "summary", AutoEllipsis = true };
    private readonly CheckBox _launch = new() { Name = "launchOption", TabIndex = 0 };
    private readonly CheckBox _delete = new() { Name = "deleteOption", TabIndex = 0 };
    private readonly StageRail _rail = new() { Name = "stageProgress", AccessibleRole = AccessibleRole.ProgressBar,
        AccessibleDescription = "按实际完成的阶段计数，不表示耗时百分比。" };
    private readonly TextBox _log = new() { Name = "details", AccessibleName = "操作详情", Multiline = true, ReadOnly = true,
        WordWrap = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, TabIndex = 0 };
    private readonly Label _footer = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _secondary = new() { Name = "secondaryAction", TabIndex = 1 };
    private readonly Button _primary = new() { Name = "primaryAction", TabIndex = 2 };
    private readonly List<Font> _fonts = new();
    private Page _page;
    private InstallStage _stage;
    private bool _showDetails;
    private bool _motionAllowed;
    private int _attemptStart;
    private string _outcome = string.Empty;
    private bool IsBusy => _page is Page.Working or Page.Opening;
    private int CompletedSteps => _page == Page.Opening ? Steps.Length : (int)_stage;

    internal InstallerForm(bool launchAfterInstall, bool update)
    {
        SuspendLayout();
        _verb = update ? "更新" : "安装";
        Text = $"CX RAI 桌面{_verb}程序";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(840, 572);
        DoubleBuffered = true;
        Font = MakeFont("Microsoft YaHei UI", 10);
        _eyebrow.Font = MakeFont(Font.Name, 9, FontStyle.Bold);
        _title.Font = MakeFont(Font.Name, 21, FontStyle.Bold);
        _hint.Font = MakeFont(Font.Name, 10.5f);
        _footer.Font = MakeFont("Segoe UI Semibold", 9);
        _primary.Font = MakeFont(Font.Name, 10, FontStyle.Bold);
        _art = new FirstLightArtwork($"Windows 桌面版   /   {_verb}程序");
        _footer.Text = $"CX RAI    /    v{typeof(InstallerForm).Assembly.GetName().Version}";
        _launch.Text = $"{_verb}完成后打开 CX RAI";
        _launch.Checked = launchAfterInstall;
        _delete.Text = $"退出时删除本次使用的{_verb}程序";
        ConfigureButton(_primary);
        ConfigureButton(_secondary);
        _primary.Click += async (_, _) =>
        {
            if (_page == Page.Welcome || _page == Page.Failed) await RunInstallAsync();
            else if (_page == Page.Complete) Finish();
        };
        _secondary.Click += (_, _) =>
        {
            if (_page == Page.Welcome) { Close(); return; }
            _showDetails = !_showDetails;
            RefreshPage();
            if (_showDetails)
            {
                _log.Focus();
                if (!IsBusy)
                {
                    _log.Select(_attemptStart, 0);
                    _log.ScrollToCaret();
                }
            }
            else _secondary.Focus();
        };
        Controls.AddRange(new Control[] { _art, _eyebrow, _title, _hint, _rail, _launch, _delete, _log, _footer, _secondary, _primary });
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch (Exception error) when (error is ArgumentException or System.IO.IOException or System.ComponentModel.Win32Exception) { }
        ApplyPreferences();
        RefreshPage();
        ResumeLayout(true);
    }

    private Font MakeFont(string family, float size, FontStyle style = FontStyle.Regular)
    {
        var font = new Font(family, size, style);
        _fonts.Add(font);
        return font;
    }

    private static void ConfigureButton(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
    }

    private void ApplyPreferences()
    {
        bool contrast = SystemInformation.HighContrast;
        BackColor = contrast ? SystemColors.Window : Color.FromArgb(21, 22, 24);
        ForeColor = contrast ? SystemColors.WindowText : Color.FromArgb(246, 246, 243);
        var secondaryText = contrast ? SystemColors.WindowText : Color.FromArgb(201, 202, 198);
        var accent = contrast ? SystemColors.Highlight : Color.FromArgb(237, 202, 146);
        _hint.ForeColor = secondaryText;
        _footer.ForeColor = contrast ? SystemColors.WindowText : Color.FromArgb(170, 174, 173);
        _primary.BackColor = accent;
        _primary.ForeColor = contrast ? SystemColors.HighlightText : Color.FromArgb(28, 26, 22);
        _primary.FlatAppearance.BorderSize = 0;
        _primary.FlatAppearance.MouseOverBackColor = contrast ? accent : Color.FromArgb(249, 218, 166);
        _primary.FlatAppearance.MouseDownBackColor = contrast ? accent : Color.FromArgb(218, 179, 118);
        _secondary.BackColor = BackColor;
        _secondary.ForeColor = ForeColor;
        _secondary.FlatAppearance.BorderColor = contrast ? SystemColors.WindowText : Color.FromArgb(98, 100, 101);
        _secondary.FlatAppearance.MouseOverBackColor = contrast ? BackColor : Color.FromArgb(46, 47, 48);
        _secondary.FlatAppearance.MouseDownBackColor = _secondary.FlatAppearance.MouseOverBackColor;
        _log.BackColor = contrast ? SystemColors.Window : Color.FromArgb(29, 30, 32);
        _log.ForeColor = ForeColor;
        SetMotionPreference(FirstLightArtwork.SystemAllowsMotion());
        SetAccent();
        if (IsHandleCreated) ApplyCaptionTheme();
        Invalidate(true);
    }

    private void SetAccent() => _rail.ForeColor = _eyebrow.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText :
        _page == Page.Failed ? Color.FromArgb(248, 173, 158) : Color.FromArgb(229, 193, 136);

    internal void SetMotionPreference(bool allowed)
    {
        _motionAllowed = allowed && !SystemInformation.HighContrast;
        UpdateMotion();
    }

    private void UpdateMotion()
    {
        if (_art == null || Disposing || IsDisposed) return;
        bool visibleMotion = _motionAllowed && Visible && WindowState != FormWindowState.Minimized && !_showDetails;
        _art.SetMotionAllowed(visibleMotion);
        _rail.ShowStage(CompletedSteps, visibleMotion && _page == Page.Working);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateMotion();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        UpdateMotion();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private void ApplyCaptionTheme()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return;
        const int UseImmersiveDarkMode = 20;
        int dark = SystemInformation.HighContrast ? 0 : 1;
        DwmSetWindowAttribute(Handle, UseImmersiveDarkMode, ref dark, sizeof(int));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyCaptionTheme();
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if ((message.Msg == 0x001A || message.Msg == 0x0015) && _art != null && !Disposing) ApplyPreferences();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var screen = Screen.FromControl(this).WorkingArea;
        Size = new Size(Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _primary.Focus();
        _art.SetScene(0, opening: true);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (IsBusy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessDialogKey(keyData);
        if (_showDetails) _secondary.PerformClick();
        else if (!IsBusy) Close();
        return true;
    }

    private async Task RunInstallAsync()
    {
        _page = Page.Working;
        _stage = InstallStage.Payload;
        _showDetails = false;
        _attemptStart = _log.TextLength;
        _outcome = string.Empty;
        RefreshPage();
        AppendLog($"开始{_verb} CX RAI。");
        var log = new Progress<string>(AppendLog);
        var stages = new Progress<InstallStage>(stage =>
        {
            if (IsDisposed || _page != Page.Working) return;
            _stage = stage;
            AppendLog($"[{(int)stage + 1}/{Steps.Length}] {Steps[(int)stage].Title}");
            RefreshPage();
        });
        try
        {
            await Task.Run(() => InstallerCore.Install(log, stages));
        }
        catch (Exception error)
        {
            if (IsDisposed) return;
            _outcome = error.Message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? $"请查看{_verb}详情。";
            AppendLog(error.ToString());
            ShowResult(Page.Failed);
            return;
        }
        if (IsDisposed) return;
        _outcome = "可以从桌面快捷方式或开始菜单打开 CX RAI。";
        if (_launch.Checked)
        {
            _page = Page.Opening;
            RefreshPage();
            try
            {
                await Task.Run(() => InstallerCore.LaunchInstalledApp(log));
                _outcome = "已请求 Windows 打开 CX RAI。以后也可以从桌面快捷方式进入。";
            }
            catch (Exception error)
            {
                AppendLog(error.ToString());
                _outcome = $"{_verb}已完成，但未能自动打开 CX RAI。请从开始菜单打开。";
            }
        }
        if (!IsDisposed) ShowResult(Page.Complete);
    }

    private void ShowResult(Page result)
    {
        _page = result;
        _showDetails = false;
        RefreshPage();
        _primary.Focus();
    }

    private void AppendLog(string message)
    {
        if (!IsDisposed) _log.AppendText(message + Environment.NewLine);
    }

    private void Finish()
    {
        if (_delete.Checked)
        {
            try { InstallerCore.ScheduleSelfDelete(); }
            catch (Exception error)
            {
                _delete.Checked = false;
                _outcome = $"未能安排删除，本次使用的{_verb}程序已保留。";
                AppendLog(error.ToString());
                RefreshPage();
                return;
            }
        }
        Close();
    }

    private void RefreshPage()
    {
        SuspendLayout();
        var step = Steps[(int)_stage];
        string counter = $"{(int)_stage + 1:00} / {Steps.Length:00}";
        (_eyebrow.Text, _title.Text, _hint.Text, _primary.Text) = _page switch
        {
            Page.Welcome => ($"桌面版   /   {_verb}向导", _verb == "更新" ? "欢迎更新 CX RAI" : "欢迎使用 CX RAI",
                $"开始{_verb}后，将关闭正在运行的 CX RAI，并配置所需组件。", $"开始{_verb}"),
            Page.Working => ($"正在{_verb}     ·     阶段 {counter}", step.Title, step.Hint, $"{_verb}中"),
            Page.Opening => ($"{_verb}完成     ·     {counter}", "正在打开 CX RAI", "应用已就绪，正在请求 Windows 启动客户端。", "正在打开"),
            Page.Failed => ($"{_verb}未完成     ·     阶段 {counter}", $"{_verb}失败：{step.Title}", _outcome, $"重试{_verb}"),
            _ => ($"桌面版   /   {_verb}完成", "CX RAI 已就绪", _outcome, "完成")
        };
        _primary.Enabled = !IsBusy;
        AcceptButton = _primary.Enabled && !_showDetails ? _primary : null;
        _secondary.Text = _page == Page.Welcome ? "取消" : _showDetails ? "返回概览" : "查看详情";
        _log.Visible = _showDetails;
        _launch.Visible = !_showDetails && (_page == Page.Welcome || _page == Page.Failed);
        _delete.Visible = !_showDetails && _page == Page.Complete;
        _rail.Visible = !_showDetails && IsBusy;
        _rail.AccessibleName = $"已完成 {CompletedSteps} 个阶段，共 {Steps.Length} 个；当前：{_title.Text}";
        SetAccent();
        ResumeLayout(true);
        UpdateMotion();
        _art.SetScene(IsBusy ? step.Framing : 0);
        Invalidate();
    }

    private sealed class StageRail : Panel
    {
        private const int SweepMs = 1600, RestMs = 2800, FrameMs = 48;
        private readonly System.Windows.Forms.Timer _clock = new();
        private int _completed = -1;
        private long _started;
        private double Elapsed => Stopwatch.GetElapsedTime(_started).TotalMilliseconds;

        internal StageRail()
        {
            DoubleBuffered = true;
            _clock.Tick += (_, _) =>
            {
                double elapsed = Elapsed;
                if (elapsed >= SweepMs + RestMs) { _started = Stopwatch.GetTimestamp(); elapsed = 0; }
                _clock.Interval = elapsed < SweepMs ? FrameMs : Math.Max(1, (int)Math.Ceiling(SweepMs + RestMs - elapsed));
                Invalidate(Segment(_completed));
            };
        }

        internal void ShowStage(int completed, bool animate)
        {
            if (completed == _completed && animate == _clock.Enabled) return;
            _clock.Stop();
            _completed = completed;
            if (animate)
            {
                _started = Stopwatch.GetTimestamp();
                _clock.Interval = FrameMs;
                _clock.Start();
            }
            Invalidate();
        }

        private Rectangle Segment(int index)
        {
            int pitch = Width + LogicalToDeviceUnits(5);
            return Rectangle.FromLTRB(index * pitch / Steps.Length, 0, (index + 1) * pitch / Steps.Length - (pitch - Width), Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool contrast = SystemInformation.HighContrast;
            using var done = new SolidBrush(contrast ? SystemColors.Highlight : ForeColor);
            using var pending = new SolidBrush(contrast ? SystemColors.Window : Color.FromArgb(70, 72, 73));
            using var outline = new Pen(contrast ? SystemColors.WindowText : ForeColor);
            for (int index = 0; index < Steps.Length; index++)
            {
                var segment = Segment(index);
                if (!e.ClipRectangle.IntersectsWith(segment)) continue;
                e.Graphics.FillRectangle(index < _completed ? done : pending, segment);
                if (index == _completed || contrast) e.Graphics.DrawRectangle(outline, segment.X, 0, segment.Width - 1, Height - 1);
                if (index != _completed || !_clock.Enabled || contrast) continue;
                float phase = (float)(Elapsed / SweepMs);
                if (phase >= 1) continue;
                float length = segment.Width * .38f;
                var band = new RectangleF(segment.X - length + phase * (segment.Width + length), 0, length, Height);
                var lit = RectangleF.Intersect(band, Rectangle.Inflate(segment, -1, -1));
                if (lit.Width <= 0 || lit.Height <= 0) continue;
                using var light = new LinearGradientBrush(band, pending.Color, Color.FromArgb(249, 218, 161), 0f);
                light.SetSigmaBellShape(.5f);
                e.Graphics.FillRectangle(light, lit);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _clock.Dispose();
            base.Dispose(disposing);
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_art == null) return;
        int Scale(int value) => LogicalToDeviceUnits(value);
        int width = ClientSize.Width, height = ClientSize.Height;
        int margin = Scale(width < Scale(650) ? 26 : 42);
        int contentWidth = Math.Max(1, width - 2 * margin);
        bool compact = height < Scale(506);
        int footerTop = height - Scale(compact ? 66 : 78);
        int artHeight = Math.Max(0, footerTop - Scale(compact ? 183 : 212));
        if (artHeight < Scale(152) || _showDetails) artHeight = 0;
        _art.Visible = artHeight > 0;
        _art.SetBounds(0, 0, width, artHeight);
        int top = artHeight + Scale(compact ? 14 : 22);
        _eyebrow.SetBounds(margin, top, contentWidth, Scale(22));
        _title.SetBounds(margin - Scale(2), top + Scale(28), contentWidth + Scale(2), Scale(46));
        _hint.SetBounds(margin, top + Scale(80), contentWidth, Scale(48));
        int optionTop = top + Scale(compact ? 131 : 136);
        _launch.SetBounds(margin, optionTop, contentWidth, Scale(30));
        _delete.Bounds = _launch.Bounds;
        _rail.SetBounds(margin, optionTop + Scale(10), contentWidth, Scale(6));
        _log.SetBounds(margin, optionTop, contentWidth, Math.Max(1, footerTop - optionTop - Scale(20)));
        int buttonWidth = Scale(width < Scale(500) ? 100 : 126);
        int buttonTop = footerTop + Scale(compact ? 12 : 16);
        _primary.SetBounds(width - margin - buttonWidth, buttonTop, buttonWidth, Scale(43));
        _secondary.SetBounds(_primary.Left - Scale(12) - Scale(100), buttonTop, Scale(100), Scale(43));
        _footer.SetBounds(margin, buttonTop, Math.Max(0, _secondary.Left - margin - Scale(12)), Scale(43));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var rule = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(64, 65, 65));
        int line = ClientSize.Height - LogicalToDeviceUnits(ClientSize.Height < LogicalToDeviceUnits(506) ? 66 : 78);
        e.Graphics.DrawLine(rule, 0, line, Width, line);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) foreach (var font in _fonts) font.Dispose();
    }
}
