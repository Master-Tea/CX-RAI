param([switch]$RecordMotion)
$ErrorActionPreference = 'Stop'
if ($RecordMotion) { $encoder = Get-Command ffmpeg.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1 }
$root = Split-Path $PSScriptRoot -Parent
$source = Join-Path $root 'CXRAIInstaller'
$screens = Join-Path $root 'artifacts/first-light'
$work = Join-Path $env:TEMP ('cxrai-first-light-probe-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
[void][IO.Directory]::CreateDirectory($screens)
$project = [xml][IO.File]::ReadAllText((Join-Path $source 'CXRAIInstaller.csproj'))
$resource = $project.SelectSingleNode('//EmbeddedResource[@LogicalName="CXRAIInstaller.FirstLight.saturn.jpg"]')
if (!$resource) { throw 'The production installer must embed the shared Saturn photograph.' }
$photo = [IO.Path]::GetFullPath((Join-Path $source $resource.Include))
$icon = [IO.Path]::GetFullPath((Join-Path $source $project.Project.PropertyGroup.ApplicationIcon))
$version = ([xml][IO.File]::ReadAllText((Join-Path $root 'CX RAI/Package.appxmanifest'))).Package.Identity.Version
$projectText = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework><UseWindowsForms>true</UseWindowsForms>
    <OutputType>Exe</OutputType><PlatformTarget>x86</PlatformTarget><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
    <Version>$version</Version><ApplicationIcon>$([Security.SecurityElement]::Escape($icon))</ApplicationIcon>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$([Security.SecurityElement]::Escape((Join-Path $source 'InstallerForm.cs')))" />
    <Compile Include="$([Security.SecurityElement]::Escape((Join-Path $source 'FirstLightArtwork.cs')))" />
    <EmbeddedResource Include="$([Security.SecurityElement]::Escape($photo))" LogicalName="$($resource.LogicalName)" />
  </ItemGroup>
</Project>
"@
$driver = @'
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace CXRAIInstaller;

internal static class InstallerCore
{
    internal static int Installs, Launches, Deletes;
    internal static bool FailDeploy, FailLaunch, StepThrough;
    internal static readonly AutoResetEvent NextStage = new(false);
    internal static readonly ManualResetEventSlim Continue = new(false);
    internal static void Install(IProgress<string> log, IProgress<InstallStage> phases)
    {
        Interlocked.Increment(ref Installs);
        foreach (var stage in Enum.GetValues<InstallStage>())
        {
            phases.Report(stage);
            if (StepThrough && !NextStage.WaitOne(TimeSpan.FromSeconds(35))) throw new TimeoutException("Stage probe gate timed out");
            if (stage == InstallStage.Deploy && FailDeploy) throw new InvalidOperationException("Windows 未能部署应用包。\r\n0x80073CF3：请检查本机架构所需的依赖项。");
        }
    }
    internal static void LaunchInstalledApp(IProgress<string> log)
    {
        Interlocked.Increment(ref Launches);
        if (!Continue.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Launch probe gate timed out");
        if (FailLaunch) throw new InvalidOperationException("无法自动打开已部署的应用。");
    }
    internal static void ScheduleSelfDelete() => Deletes++;
}

internal class Probe
{
    private static int _checks;
    private static string _output = "";
    private static void Check(bool result, string reason)
    {
        if (!result) throw new Exception(reason);
        _checks++;
    }
    private static T Part<T>(Form form, string name) where T : Control => (T)form.Controls[name]!;
    private static Button Primary(Form form) => Part<Button>(form, "primaryAction");
    private static Button Secondary(Form form) => Part<Button>(form, "secondaryAction");
    private static FirstLightArtwork Art(Form form) => form.Controls.OfType<FirstLightArtwork>().Single();
    private static System.Windows.Forms.Timer Clock(Control owner) => (System.Windows.Forms.Timer)owner.GetType()
        .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
        .Single(field => field.FieldType == typeof(System.Windows.Forms.Timer)).GetValue(owner)!;

    [DllImport("user32.dll")] private static extern bool GetKeyboardState([Out] byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr value, IntPtr data);
    private static void Key(Form form, Keys key)
    {
        var previous = new byte[256];
        var modifiers = new byte[256];
        if (key.HasFlag(Keys.Shift)) modifiers[(int)Keys.ShiftKey] = modifiers[(int)Keys.LShiftKey] = 0x80;
        if (!GetKeyboardState(previous) || !SetKeyboardState(modifiers)) throw new Exception("Cannot set probe thread modifier state");
        try
        {
            var target = form.ActiveControl ?? form;
            var message = Message.Create(target.Handle, 0x0100, (IntPtr)(int)(key & Keys.KeyCode), (IntPtr)1);
            if (!target.PreProcessMessage(ref message)) throw new Exception($"Dialog did not process {key} at {target.Name}");
        }
        finally { SetKeyboardState(previous); }
    }
    private static void Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > 5) throw new TimeoutException("UI did not reach the expected state");
            Application.DoEvents();
            Thread.Sleep(8);
        }
    }
    private static Bitmap Frame(Control control)
    {
        var output = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(output, new Rectangle(Point.Empty, control.Size));
        return output;
    }
    private static void Pump(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        Until(() => clock.ElapsedMilliseconds >= milliseconds);
    }
    private static byte[] Pixels(Bitmap frame)
    {
        var data = frame.LockBits(new Rectangle(Point.Empty, frame.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            return pixels;
        }
        finally { frame.UnlockBits(data); }
    }
    private static bool SameFrame(Bitmap left, Bitmap right) => left.Size == right.Size && Pixels(left).AsSpan().SequenceEqual(Pixels(right));
    private static Bitmap ClientFrame(Form form)
    {
        form.Update();
        using var frame = Frame(form);
        var origin = form.PointToScreen(Point.Empty);
        var client = new Rectangle(origin.X - form.Left, origin.Y - form.Top, form.ClientSize.Width, form.ClientSize.Height);
        return frame.Clone(client, PixelFormat.Format24bppRgb);
    }
    private static void Capture(Form form, string name)
    {
        using var pixels = ClientFrame(form);
        pixels.Save(Path.Combine(_output, "installer-" + name + ".png"), ImageFormat.Png);
    }
    private static InstallerForm Open(bool launch, bool update)
    {
        var form = new InstallerForm(launch, update) { ShowInTaskbar = false, Opacity = 0 };
        form.Show();
        Application.DoEvents();
        return form;
    }
    private static void CheckLayout(Form form)
    {
        var visible = form.Controls.Cast<Control>().Where(control => control.Visible).ToArray();
        foreach (var control in visible)
        {
            if (!form.ClientRectangle.Contains(control.Bounds) || visible.Any(other => other != control && other.Bounds.IntersectsWith(control.Bounds)))
                throw new Exception($"Clipped/overlapping {control.Name} at {form.DeviceDpi} DPI: {control.Bounds}");
            if (control is not (ButtonBase or Label)) continue;
            var preferred = control.GetPreferredSize(new Size(control.Width, 0));
            if (preferred.Width > control.Width || preferred.Height > control.Height)
                throw new Exception($"Clipped text '{control.Text}': {preferred} in {control.Size} at {form.DeviceDpi} DPI");
        }
        Check(true, "Layout and text fit");
    }
    private static void AdvanceTo(Form form, string heading)
    {
        InstallerCore.NextStage.Set();
        Until(() => Part<Label>(form, "heading").Text == heading);
    }
    private static double ChangedPhoto(Bitmap before, Bitmap after)
    {
        int changed = 0, total = 0;
        for (int row = before.Height / 10; row < before.Height * .85; row += 6)
            for (int col = before.Width / 2; col < before.Width * .9; col += 6)
            {
                var left = before.GetPixel(col, row);
                var right = after.GetPixel(col, row);
                if (Math.Abs(left.R - right.R) + Math.Abs(left.G - right.G) + Math.Abs(left.B - right.B) > 25) changed++;
                total++;
            }
        return (double)changed / total;
    }
    private static void CheckBusyMotion(InstallerForm form, Bitmap welcome)
    {
        var rail = Part<Panel>(form,"stageProgress");
        var art = Art(form);
        var sweep = Clock(rail);
        var camera = Clock(art);
        var counter = rail.AccessibleName;
        form.SetMotionPreference(false);
        using var neutral = Frame(art);
        using var still = Frame(rail);
        Pump(220);
        using var later = Frame(rail);
        Check(!sweep.Enabled && !camera.Enabled && SameFrame(welcome, neutral) && SameFrame(still, later), "Reduced motion must stop both clocks and leave the welcome crop and rail pixel-identical");
        SendMessage(form.Handle, 0x001A, IntPtr.Zero, IntPtr.Zero);
        Check(sweep.Enabled == FirstLightArtwork.SystemAllowsMotion(), "WM_SETTINGCHANGE must re-read the Windows animation preference during deployment");
        if (SystemInformation.HighContrast) { Capture(form,"progress"); return; }

        form.SetMotionPreference(true);
        Pump(350);
        using var lead = Frame(rail);
        Pump(450);
        using var middle = Frame(rail);
        int pitch = rail.Width + rail.LogicalToDeviceUnits(5);
        int start = 2 * pitch / 5, end = 3 * pitch / 5 - (pitch - rail.Width);
        int changed = 0;
        for (int row = 0; row < rail.Height; row++)
            for (int col = 0; col < rail.Width; col++)
            {
                if (lead.GetPixel(col,row) == middle.GetPixel(col,row)) continue;
                if (col <= start || col >= end - 1 || row == 0 || row == rail.Height - 1) throw new Exception("Activity moved outside the current segment");
                changed++;
            }
        Check(changed > (end - start) && counter == rail.AccessibleName && Part<Label>(form,"eyebrow").Text.Contains("03 / 05"), "Only the active segment changes pixels; count and accessible progress stay fixed");
        Capture(form,"progress");
        Until(() => sweep.Interval > 1000);
        using var rest = Frame(rail);
        Check(SameFrame(still, rest), "The glint must disappear entirely and sleep between sweeps");
        Until(() => sweep.Interval < 100);
        Pump(360);
        using var again = Frame(rail);
        Check(!SameFrame(rest, again) && counter == rail.AccessibleName, "A long unchanged Windows operation must pulse again without reporting more progress");
        form.WindowState = FormWindowState.Minimized;
        Application.DoEvents();
        Check(!sweep.Enabled && !camera.Enabled, "Minimizing must stop all animation clocks");
        form.WindowState = FormWindowState.Normal;
        Until(() => sweep.Enabled);
        form.Hide();
        Check(!sweep.Enabled && !camera.Enabled, "Hidden windows must not animate");
        form.Show();
        Until(() => sweep.Enabled);
        Console.WriteLine($"Busy stage: {changed} changing pixels confined to segment 3/5; counted progress unchanged through rest, minimize and restore.");
    }
    private static void RecordPreview(string frames)
    {
        if (SystemInformation.HighContrast) throw new Exception("Motion preview requires a non-high-contrast probe desktop");
        using var form = Open(false,true);
        form.SetMotionPreference(true);
        InstallerCore.StepThrough = true;
        int written = 0;
        void Film(int count)
        {
            var clock = Stopwatch.StartNew();
            for (int index = 0; index < count; index++)
            {
                Until(() => clock.ElapsedMilliseconds >= index * 100);
                Application.DoEvents();
                using var client = ClientFrame(form);
                using var small = new Bitmap(720, (int)Math.Round(720.0 * client.Height / client.Width), PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(small))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(client, new Rectangle(Point.Empty,small.Size), 0, 0, client.Width, client.Height, GraphicsUnit.Pixel);
                }
                small.Save(Path.Combine(frames,$"frame-{written++:000}.bmp"), ImageFormat.Bmp);
            }
            Until(() => clock.ElapsedMilliseconds >= count * 100);
        }
        Film(12);
        Key(form,Keys.Enter);
        Until(() => Part<TextBox>(form,"details").Text.Contains("[1/5]"));
        Film(12);
        AdvanceTo(form,"准备 Windows 环境"); Film(12);
        AdvanceTo(form,"部署 CX RAI"); Film(54);
        AdvanceTo(form,"校验应用注册"); Film(12);
        AdvanceTo(form,"设置桌面入口"); Film(12);
        AdvanceTo(form,"CX RAI 已就绪"); Film(14);
        Console.WriteLine($"Captured {written} real WinForms client frames at 10 fps with gated offline stages.");
    }
    [STAThread]
    private static int Main(string[] args)
    {
        _output = args[0];
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Control.CheckForIllegalCrossThreadCalls = true;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        int exit = 1;
        using var context = new ApplicationContext();
        void RunOnIdle(object? sender, EventArgs unused)
        {
            Application.Idle -= RunOnIdle;
            try { RunChecks(); if (args.Length == 2) RecordPreview(args[1]); exit = 0; }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { context.ExitThread(); }
        }
        Application.Idle += RunOnIdle;
        Application.Run(context);
        return exit;
    }
    private static void RunChecks()
    {
            Check(!Environment.Is64BitProcess, "Probe must run using the x86 desktop runtime");
            using (var form = Open(true,false))
            {
                Check(Primary(form).Text == "开始安装" && Part<CheckBox>(form,"launchOption").Checked, "Install welcome/options");
                form.SetMotionPreference(false);
                CheckLayout(form);
                Console.WriteLine($"Native window: {form.DeviceDpi} DPI ({form.DeviceDpi / 96.0:P0}), client {form.ClientSize.Width}x{form.ClientSize.Height}, {Application.HighDpiMode}, high contrast={SystemInformation.HighContrast}.");
                Capture(form,"welcome");
                Secondary(form).PerformClick();
                Check(form.IsDisposed && InstallerCore.Installs == 0 && InstallerCore.Deletes == 0, "Cancel without performing any operation");
            }
            {
                using var form = Open(false,true);
                var launch = Part<CheckBox>(form,"launchOption");
                var delete = Part<CheckBox>(form,"deleteOption");
                var log = Part<TextBox>(form,"details");
                Check(form.Text.Contains("更新程序") && Part<Label>(form,"heading").Text == "欢迎更新 CX RAI" && Primary(form).Text == "开始更新" && !launch.Checked && !delete.Visible && InstallerCore.Installs == 0, "Update welcome and --no-launch");
                form.SetMotionPreference(false);
                using var welcome = Frame(Art(form));
                Capture(form,"update");
                Check(form.ActiveControl == Primary(form), "Initial focus must be on the explicit confirmation");
                Key(form,Keys.Tab);
                Check(form.ActiveControl == launch && InstallerCore.Installs == 0, "Tab must reach launch preference without installing");
                Key(form,Keys.Shift | Keys.Tab);
                Check(form.ActiveControl == Primary(form), "Shift+Tab must return to the primary button");
                Key(form,Keys.Shift | Keys.Tab);
                Check(form.ActiveControl == Secondary(form), "Cancel must be keyboard reachable");
                Key(form,Keys.Tab);
                form.SetMotionPreference(true);
                InstallerCore.FailDeploy = true;
                InstallerCore.StepThrough = true;
                Key(form,Keys.Enter);
                Until(() => log.Text.Contains("[1/5]"));
                Check(InstallerCore.Installs == 1 && Primary(form).Text == "更新中", "Enter must confirm the update exactly once");
                var fixedBounds = form.Controls.Cast<Control>().Select(control => control.Bounds).ToArray();
                var focus = form.ActiveControl;
                Until(() => !Clock(Art(form)).Enabled);
                using var payload = Frame(Art(form));
                AdvanceTo(form,"准备 Windows 环境");
                Key(form,Keys.Escape);
                Pump(370);
                using var intermediate = Frame(Art(form));
                Check(fixedBounds.SequenceEqual(form.Controls.Cast<Control>().Select(control => control.Bounds)) && form.ActiveControl == focus, "Even mid-transition, Escape must not leave a busy window or move focus/controls");
                Until(() => !Clock(Art(form)).Enabled);
                using var environment = Frame(Art(form));
                if (!SystemInformation.HighContrast)
                {
                    double change = ChangedPhoto(payload, environment);
                    Check(change > .06 && ChangedPhoto(payload,intermediate) > .01 && ChangedPhoto(intermediate,environment) > .01, $"Distinct photo crops and intermediate easing frame expected, measured change {change:P1}");
                    Console.WriteLine($"Adjacent phases: {change:P1} of sampled Saturn pixels visibly changed; intermediate frame differs from both ends.");
                }
                Check(fixedBounds.SequenceEqual(form.Controls.Cast<Control>().Select(control => control.Bounds)) && form.ActiveControl == focus, "Camera changes must not move controls or steal focus");
                AdvanceTo(form,"部署 CX RAI");
                var rail = Part<Panel>(form,"stageProgress");
                Check(!Primary(form).Enabled && rail.Visible && rail.AccessibleName!.Contains("已完成 2 个阶段"), "Completed progress tracks only real phase boundaries");
                Primary(form).PerformClick();
                Key(form,Keys.Escape);
                form.Close();
                Check(!form.IsDisposed && InstallerCore.Installs == 1, "Do not interrupt or start another deployment");
                CheckBusyMotion(form,welcome);
                Secondary(form).Focus();
                Key(form,Keys.Enter);
                Check(log.Focused && log.Visible && log.Text.Contains("[3/5]") && !Clock(rail).Enabled && !Clock(Art(form)).Enabled, "Live details receive focus and suspend hidden motion");
                Key(form,Keys.Escape);
                Check(!log.Visible && Secondary(form).Focused && !form.IsDisposed, "Escape from details must restore overview and button focus");
                CheckLayout(form);
                InstallerCore.NextStage.Set();
                Until(() => Primary(form).Text == "重试更新");
                Check(!Clock(rail).Enabled && form.ActiveControl == Primary(form), "Failure stops activity and focuses retry");
                Check(!log.Visible && Part<Label>(form,"heading").Text.Contains("部署") && InstallerCore.Launches == 0 && !delete.Visible, $"Failure state: details={log.Visible}, title={Part<Label>(form,"heading").Text}, launches={InstallerCore.Launches}, delete={delete.Visible}");
                Until(() => !Clock(Art(form)).Enabled);
                Capture(form,"failure");
                Secondary(form).PerformClick();
                Check(log.Visible && log.ReadOnly && log.Text.Contains("0x80073CF3"), "Full error available in selectable details");
                CheckLayout(form);
                Capture(form,"details");
                Key(form,Keys.Escape);
                InstallerCore.FailDeploy = false;
                InstallerCore.StepThrough = false;
                Key(form,Keys.Tab);
                Key(form,Keys.Enter);
                Until(() => Primary(form).Text == "完成");
                Check(InstallerCore.Installs == 2 && InstallerCore.Launches == 0 && delete.Visible && !delete.Checked && delete.Text.Contains("更新程序"), "Retry succeeds, honoring no launch and default retention");
                Until(() => !Clock(Art(form)).Enabled);
                Capture(form,"complete");
                var normal = form.ClientSize;
                form.ClientSize = form.LogicalToDeviceUnits(new Size(512,396));
                CheckLayout(form);
                Check(form.ClientRectangle.Contains(Primary(form).Bounds) && delete.Bottom < Primary(form).Top && !Secondary(form).Bounds.IntersectsWith(Primary(form).Bounds), "Compact layout keeps completion choices accessible");
                form.ClientSize = normal;
                Primary(form).PerformClick();
                Check(form.IsDisposed && InstallerCore.Deletes == 0, "Finish preserves setup by default");
            }
            foreach (bool confirmDelete in new[] { false, true })
            {
                using var form = Open(true,false);
                InstallerCore.FailLaunch = confirmDelete;
                InstallerCore.Continue.Reset();
                Primary(form).PerformClick();
                Until(() => Primary(form).Text == "正在打开");
                var rail = Part<Panel>(form,"stageProgress");
                Check(!Primary(form).Enabled && !Clock(rail).Enabled && rail.AccessibleName!.Contains("已完成 5 个阶段"), "Deployment must be complete and activity stopped before automatic launch");
                InstallerCore.Continue.Set();
                Until(() => Primary(form).Text == "完成");
                Check(Part<Label>(form,"summary").Text.Contains(confirmDelete ? "未能自动打开" : "桌面快捷方式"), "Launch failure must not become deployment failure");
                Part<CheckBox>(form,"deleteOption").Checked = true;
                Check(InstallerCore.Deletes == 0, "Checking the delete option alone must not schedule deletion");
                if (confirmDelete) Primary(form).PerformClick(); else form.Close();
                Check(InstallerCore.Deletes == (confirmDelete ? 1 : 0), "Only explicit completion can schedule deletion");
            }
            Check(InstallerCore.Launches == 2, "Default automatic launch occurs once per successful attempt");
            Console.WriteLine($"PASS: {_checks} checks; six native window captures. No deployment, launch, real user shortcut or deletion performed.");
    }
}
'@
try {
    $proj = Join-Path $work 'Probe.csproj'
    [IO.File]::WriteAllText($proj, $projectText)
    [IO.File]::WriteAllText((Join-Path $work 'Probe.cs'), $driver)
    & dotnet publish $proj -c Release -r win-x86 --self-contained true -o (Join-Path $work 'probe') -p:NuGetAudit=false --nologo
    if ($LASTEXITCODE) { throw 'Offline x86 UI probe failed to build.' }
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $work 'probe/Probe.exe'
    $start.Arguments = '"' + $screens + '"'
    if ($RecordMotion) {
        $frames = Join-Path $work 'frames'
        [void][IO.Directory]::CreateDirectory($frames)
        $start.Arguments += ' "' + $frames + '"'
    }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = 'Hidden'
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (!$process.WaitForExit(90000)) { $process.Kill(); $process.WaitForExit(); throw 'Window probe timed out.' }
    if ($process.ExitCode) { throw "Native window probe failed: $($stdout.Result) $($stderr.Result)" }
    $stdout.Result.Trim()
    if ($RecordMotion) {
        $preview = Join-Path $work 'installer-motion.webp'
        & $encoder.Source -hide_banner -loglevel error -framerate 10 -i (Join-Path $frames 'frame-%03d.bmp') -c:v libwebp_anim -quality 83 -loop 0 $preview
        if ($LASTEXITCODE -or !(Test-Path -LiteralPath $preview -PathType Leaf)) { throw 'Motion preview encoding failed.' }
        Copy-Item -LiteralPath $preview -Destination (Join-Path $screens 'installer-motion.webp') -Force
        'Motion preview: installer-motion.webp ({0:N0} KB)' -f ((Get-Item -LiteralPath $preview).Length / 1KB)
    }
    $screens
}
finally {
    $resolved = [IO.Path]::GetFullPath($work)
    $tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
    if (!$resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^cxrai-first-light-probe-[a-f0-9]{32}$') { throw 'Unsafe probe cleanup path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
