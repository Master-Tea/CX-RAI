using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace CXRAIInstaller;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool launchAfterInstall = !HasArgument(args, "--no-launch");
        if (HasArgument(args, "--silent"))
        {
            Environment.ExitCode = InstallerCore.InstallSilent(launchAfterInstall);
            return;
        }

        bool update = HasArgument(args, "--update") || InstallerCore.IsRegisteredForCurrentUser();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new InstallerForm(launchAfterInstall, update));
    }

    private static bool HasArgument(string[] args, string name)
    {
        return args.Any(argument => string.Equals(argument, name, StringComparison.OrdinalIgnoreCase));
    }
}

internal static class InstallerCore
{
    private const string AppModelUnlockPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock";
    private const string PackageBundleName = "CX RAI.appxbundle";
    private const string CertificateName = "CX RAI.cer";
    private const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CX-Work-CX-RAI-RICK";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string packageFamilyName, ref uint count, IntPtr names, ref uint bufferLength, IntPtr buffer);

    public static bool IsRegisteredForCurrentUser()
    {
        uint count = 0, bufferLength = 0;
        const int ErrorInsufficientBuffer = 122;
        return GetPackagesByPackageFamily("CX-Work-CX-RAI-RICK_pphd42ybdpbr6", ref count, IntPtr.Zero, ref bufferLength, IntPtr.Zero) == ErrorInsufficientBuffer && count > 0;
    }

    public static void Install(IProgress<string> progress, IProgress<InstallStage>? stages = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("CX RAI 桌面安装程序只能在 Windows 上运行。");
        }

        stages?.Report(InstallStage.Payload);
        var payloadRoot = FindPayloadRoot();
        var architecture = Environment.Is64BitOperatingSystem ? "x64" : "x86";
        var bundlePath = Path.Combine(payloadRoot, PackageBundleName);
        var certificatePath = Path.Combine(payloadRoot, CertificateName);
        var dependencyDirectory = Path.Combine(payloadRoot, "Dependencies", architecture);

        EnsureFile(bundlePath, "缺少 CX RAI 桌面应用包");
        EnsureFile(certificatePath, "缺少 CX RAI 签名证书");
        if (!Directory.Exists(dependencyDirectory))
        {
            throw new InvalidOperationException($"缺少 {architecture} 依赖目录。");
        }

        var dependencies = Directory.GetFiles(dependencyDirectory, "*.appx")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (dependencies.Length == 0)
        {
            throw new InvalidOperationException($"未找到 {architecture} 架构的 AppX 依赖。");
        }

        progress.Report($"检测到操作系统架构：{architecture}");
        stages?.Report(InstallStage.Prerequisites);
        StopRunningApplications(progress);
        EnsurePrerequisites(progress, certificatePath);

        stages?.Report(InstallStage.Deploy);
        progress.Report($"正在部署 CX RAI 应用包及所需的 {architecture} 架构依赖。");
        InstallAppx(bundlePath, dependencies);
        stages?.Report(InstallStage.Verify);
        var registration = VerifyRegistration(progress, bundlePath);
        stages?.Report(InstallStage.Desktop);
        RegisterAddRemoveProgram(registration.InstallLocation);

        var interactiveUser = GetInteractiveUserName();
        var currentUser = WindowsIdentity.GetCurrent().Name;
        bool differentUser = !string.IsNullOrWhiteSpace(interactiveUser) &&
            !string.Equals(interactiveUser, currentUser, StringComparison.OrdinalIgnoreCase);
        string desktop = Environment.GetFolderPath(differentUser
            ? Environment.SpecialFolder.CommonDesktopDirectory : Environment.SpecialFolder.DesktopDirectory);
        RunWindowsPowerShell(BuildDesktopShortcutScript(registration.PackageFamilyName, registration.InstallLocation, desktop), "无法创建桌面快捷方式");
        progress.Report("已创建桌面快捷方式：CX RAI。");
        if (differentUser)
        {
            // 用另一个管理员账户提权时，应用只注册到了管理员；再为所有用户预置一份，
            // 登录用户下次登录后即可使用，避免点击开始菜单报「未安装该应用」。
            ProvisionForAllUsers(progress, bundlePath, dependencies);
        }

        progress.Report("CX RAI 已部署。");
    }

    private static string BuildDesktopShortcutScript(string packageFamilyName, string installLocation, string desktop)
    {
        return new StringBuilder()
            .AppendLine("$ErrorActionPreference = 'Stop'")
            .Append("$desktop = ").AppendLine(QuotePowerShell(desktop))
            .AppendLine("if (-not (Test-Path -LiteralPath $desktop -PathType Container)) { throw '桌面目录不可用' }")
            .AppendLine("$shell = New-Object -ComObject WScript.Shell")
            .AppendLine("$shortcut = $shell.CreateShortcut((Join-Path $desktop 'CX RAI.lnk'))")
            .AppendLine("$shortcut.TargetPath = Join-Path $env:WINDIR 'explorer.exe'")
            .Append("$shortcut.Arguments = ").AppendLine(QuotePowerShell("shell:AppsFolder\\" + packageFamilyName + "!App"))
            .Append("$shortcut.IconLocation = ").AppendLine(QuotePowerShell(Path.Combine(installLocation, "CXRAIHelper.exe") + ",0"))
            .AppendLine("$shortcut.Description = '打开 CX RAI'")
            .AppendLine("$shortcut.Save()")
            .ToString();
    }

    public static int InstallSilent(bool launchAfterInstall = true)
    {
        // winget 等无人值守场景：不显示窗口，成功返回 0，失败把详情写入日志后返回 1。
        WriteDiagnostic("silent install started");
        try
        {
            Install(new Progress<string>(_ => { }));
            WriteDiagnostic("silent install succeeded");
            if (launchAfterInstall)
            {
                try { LaunchInstalledApp(new Progress<string>(_ => { })); }
                catch (Exception error) { WriteDiagnostic("installed; automatic launch unavailable: " + error.GetType().Name); }
            }
            return 0;
        }
        catch (Exception exception)
        {
            WriteDiagnostic("silent install failed: " + exception);
            WriteSilentFailureLog(exception);
            return 1;
        }
    }

    public static void LaunchInstalledApp(IProgress<string> progress)
    {
        string script = "$ErrorActionPreference='Stop'; $p=Get-AppxPackage -Name 'CX-Work-CX-RAI-RICK'; " +
            "if(!$p){throw 'Installed CX RAI registration not found'}; " +
            "Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('shell:AppsFolder\\'+$p.PackageFamilyName+'!App')";
        string interactive = GetInteractiveUserName();
        if (!string.IsNullOrWhiteSpace(interactive) && !string.Equals(interactive, WindowsIdentity.GetCurrent().Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("当前安装使用另一个管理员账号，请在登录用户的开始菜单打开 CX RAI。");
        RunWindowsPowerShell(script, "无法自动打开已安装的 CX RAI");
        progress.Report("已请求打开 CX RAI。");
    }

    public static void ScheduleSelfDelete()
    {
        var installerPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(installerPath) ||
            !string.Equals(Path.GetExtension(installerPath), ".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(installerPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var script = $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Remove-Item -LiteralPath {QuotePowerShell(installerPath)} -Force";
        using var cleaner = Process.Start(PowerShellStartInfo(script)) ?? throw new InvalidOperationException("无法安排删除此程序。");
    }

    private static void EnsurePrerequisites(IProgress<string> progress, string certificatePath)
    {
        if (!IsProcessElevated())
        {
            throw new InvalidOperationException("安装签名证书并打开旁加载权限需要管理员权限。");
        }

        // AppX 部署服务以 SYSTEM 运行，只检查机器级证书存储：证书必须装到
        // LocalMachine\TrustedPeople，用户级存储对部署服务不可见（0x800B0109）。
        if (IsCertificateTrusted(certificatePath))
        {
            progress.Report("签名证书已就绪。");
        }
        else
        {
            progress.Report("正在安装 CX RAI 签名证书...");
            InstallCertificate(certificatePath);
        }

        if (!IsSideloadingEnabled())
        {
            progress.Report("正在打开旁加载应用权限...");
            EnableSideloading();
        }
    }

    private static bool IsProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool IsCertificateTrusted(string certificatePath)
    {
        try
        {
            using var certificate = new X509Certificate2(certificatePath);
            var thumbprint = certificate.Thumbprint?.Replace(" ", string.Empty, StringComparison.Ordinal) ?? string.Empty;
            foreach (var storeLocation in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                try
                {
                    using var store = new X509Store(StoreName.TrustedPeople, storeLocation);
                    store.Open(OpenFlags.ReadOnly);
                    if (store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false).Count > 0)
                    {
                        return true;
                    }
                }
                catch
                {
                    // 某个证书存储不可读时继续检查下一个。
                }
            }

            return false;
        }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsSideloadingEnabled()
    {
        try
        {
            var registryView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, registryView);
            using var key = baseKey.OpenSubKey(AppModelUnlockPath);
            return key?.GetValue("AllowAllTrustedApps") is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteSilentFailureLog(Exception exception)
    {
        try
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "CXRAIInstaller.log"), exception.ToString(), Encoding.UTF8);
        }
        catch
        {
        }

        try
        {
            // winget 会收集安装器输出用于校验日志，附加到父进程控制台便于无人值守排障。
            AttachConsole(AttachParentProcess);
            Console.Error.WriteLine("[CXRAIInstaller] " + exception);
            Console.Error.Flush();
        }
        catch
        {
        }
    }

    private static void WriteDiagnostic(string message)
    {
        var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine;
        AppendDiagnostic(Path.Combine(Path.GetTempPath(), "CXRAIInstaller.log"), line);

        // 校验环境会收集 winget 的 DiagOutputDir，写同前缀文件便于无人值守排障。
        try
        {
            var diagnosticDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages", "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", "LocalState", "DiagOutputDir");
            if (Directory.Exists(diagnosticDirectory))
            {
                AppendDiagnostic(Path.Combine(diagnosticDirectory, "WinGet-CXRAIInstaller.log"), line);
            }
        }
        catch
        {
        }
    }

    private static void AppendDiagnostic(string path, string content)
    {
        try
        {
            File.AppendAllText(path, content, Encoding.UTF8);
        }
        catch
        {
        }
    }

    private const uint AttachParentProcess = 0xFFFFFFFF;
    private const int WtsUserName = 5;
    private const int WtsDomainName = 7;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformationW(IntPtr hServer, uint sessionId, int wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    private static string GetInteractiveUserName()
    {
        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == 0xFFFFFFFF)
        {
            return string.Empty;
        }

        var userName = QuerySessionString(sessionId, WtsUserName);
        if (string.IsNullOrWhiteSpace(userName))
        {
            return string.Empty;
        }

        var domainName = QuerySessionString(sessionId, WtsDomainName);
        return string.IsNullOrWhiteSpace(domainName) ? userName : domainName + "\\" + userName;
    }

    private static string QuerySessionString(uint sessionId, int infoClass)
    {
        var buffer = IntPtr.Zero;
        try
        {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, infoClass, out buffer, out var bytes) || buffer == IntPtr.Zero)
            {
                return string.Empty;
            }

            return bytes > 1 ? Marshal.PtrToStringUni(buffer)?.Trim() ?? string.Empty : string.Empty;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                WTSFreeMemory(buffer);
            }
        }
    }

    private static void ProvisionForAllUsers(IProgress<string> progress, string bundlePath, IReadOnlyCollection<string> dependencies)
    {
        try
        {
            var script = new StringBuilder()
                .AppendLine("$ErrorActionPreference = 'Stop'")
                .Append("Add-AppxProvisionedPackage -Online -PackagePath ")
                .Append(QuotePowerShell(bundlePath))
                .Append(" -DependencyPackagePath @(")
                .Append(string.Join(",", dependencies.Select(QuotePowerShell)))
                .AppendLine(") -SkipLicense | Out-Null")
                .ToString();

            RunWindowsPowerShell(script, "为所有用户预置应用失败");
            progress.Report("已为所有用户预置应用；其他账户首次登录后即可使用。");
        }
        catch (Exception exception)
        {
            // 预置失败不影响当前管理员账户的安装结果。
            progress.Report("提示：为其他用户预置应用失败：" + exception.Message);
        }
    }

    private static string FindPayloadRoot()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "payload"),
            Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? string.Empty, "payload")
        };

        var payloadRoot = candidates
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (payloadRoot == null)
        {
            throw new DirectoryNotFoundException("安装包内容不完整，未找到内置 payload 目录。");
        }

        return payloadRoot;
    }

    private static void EnsureFile(string path, string message)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(message, path);
        }
    }

    private static void StopRunningApplications(IProgress<string> progress)
    {
        foreach (var processName in new[] { "CX RAI", "CXRAIHelper", "CXRAIHelperAdmin" })
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (!process.HasExited)
                    {
                        progress.Report($"正在关闭运行中的 {processName}...");
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(5000);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    throw new InvalidOperationException($"无法关闭进程 {processName}，请先退出 CX RAI 后重试。", exception);
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
    }

    private static void InstallCertificate(string certificatePath)
    {
        using var certificate = new X509Certificate2(certificatePath);
        using var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);

        var thumbprint = certificate.Thumbprint?.Replace(" ", string.Empty, StringComparison.Ordinal) ?? string.Empty;
        if (store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false).Count == 0)
        {
            store.Add(certificate);
        }
    }

    private static void EnableSideloading()
    {
        var registryView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, registryView);
        using var key = baseKey.CreateSubKey(AppModelUnlockPath, writable: true)
            ?? throw new InvalidOperationException("无法打开旁加载设置注册表项。");

        key.SetValue("AllowAllTrustedApps", 1, RegistryValueKind.DWord);
        var value = key.GetValue("AllowAllTrustedApps");
        if (value is not int intValue || intValue != 1)
        {
            throw new InvalidOperationException("旁加载应用权限未能成功打开，可能被系统策略禁止。");
        }
    }

    private static void InstallAppx(string bundlePath, IReadOnlyCollection<string> dependencies)
    {
        var script = new StringBuilder()
            .AppendLine("$ErrorActionPreference = 'Stop'")
            .AppendLine("$ProgressPreference = 'SilentlyContinue'")
            .Append("$dependencies = @(")
            .Append(string.Join(",", dependencies.Select(QuotePowerShell)))
            .AppendLine(")")
            .Append("$bundle = ")
            .AppendLine(QuotePowerShell(bundlePath))
            // 先在当前用户上下文里直接安装（依赖已随系统或历史安装就位时一步成功）；
            // 只有确实缺少框架包时才带 -DependencyPath 重试。把未被引用的依赖包传给
            // -DependencyPath 会触发 0x80073CF3「提供了程序包但未使用该程序包」。
            // 0x80073CFB：已安装同版本号但内容不同的包，Windows 禁止覆盖。输出纯文本说明，
            // 避免把 PowerShell 的 CLIXML 错误流原样显示给用户。
            .AppendLine("function Write-InstallError($err) {")
            .AppendLine("    $e = $err.Exception")
            .AppendLine("    if ($e.HResult -eq -2147009285 -or $e.Message -match '0x80073CFB') {")
            .AppendLine("        [Console]::Error.WriteLine('已安装的 CX RAI 与本安装包版本号相同但内容不同（0x80073CFB），Windows 禁止覆盖安装。请安装更高版本的安装包，或先在“设置 > 应用”中卸载 CX RAI 后重试。')")
            .AppendLine("    } else {")
            .AppendLine("        [Console]::Error.WriteLine($e.Message)")
            .AppendLine("    }")
            .AppendLine("    exit 1")
            .AppendLine("}")
            .AppendLine("try {")
            .AppendLine("    Add-AppxPackage -Path $bundle -ForceApplicationShutdown")
            .AppendLine("} catch {")
            .AppendLine("    if ($_.Exception.HResult -eq -2147009285 -or $_.Exception.Message -match '0x80073CFB') { Write-InstallError $_ }")
            .AppendLine("    try {")
            .AppendLine("        Add-AppxPackage -Path $bundle -DependencyPath $dependencies -ForceApplicationShutdown")
            .AppendLine("    } catch {")
            .AppendLine("        Write-InstallError $_")
            .AppendLine("    }")
            .AppendLine("}")
            .ToString();

        RunWindowsPowerShell(script, "AppX 部署失败");
    }

    private static (string PackageFamilyName, string InstallLocation) VerifyRegistration(IProgress<string> progress, string bundlePath)
    {
        var packageName = ReadBundlePackageName(bundlePath);
        var script = new StringBuilder()
            .AppendLine("$ErrorActionPreference = 'Stop'")
            .AppendLine("$ProgressPreference = 'SilentlyContinue'")
            .Append("$package = Get-AppxPackage -Name ")
            .Append(QuotePowerShell(packageName))
            .AppendLine(" | Where-Object { $_.IsResourcePackage -ne $true -and $_.PackageFullName -notmatch '_scale-' } | Select-Object -First 1")
            .AppendLine("if (-not $package) { throw '应用未在当前登录用户下注册。' }")
            .AppendLine("$manifest = Get-AppxPackageManifest -Package $package.PackageFullName")
            .AppendLine("$entry = $manifest.Package.Applications.Application | Where-Object { $_.Id -eq 'App' } | Select-Object -First 1")
            .AppendLine("if (-not $entry) { throw '应用清单缺少 Application Id=App，开始菜单入口无法启动。' }")
            .AppendLine("Write-Output ('PFN=' + $package.PackageFamilyName)")
            .AppendLine("Write-Output ('LOC=' + $package.InstallLocation)")
            .ToString();

        var output = RunWindowsPowerShell(script, "应用注册校验失败");
        var packageFamilyName = string.Empty;
        var installLocation = string.Empty;
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("PFN=", StringComparison.Ordinal))
            {
                packageFamilyName = line.Substring("PFN=".Length);
            }
            else if (line.StartsWith("LOC=", StringComparison.Ordinal))
            {
                installLocation = line.Substring("LOC=".Length);
            }
        }

        if (string.IsNullOrWhiteSpace(packageFamilyName))
        {
            throw new InvalidOperationException("应用注册校验失败：未获取到 PackageFamilyName。");
        }

        progress.Report($"注册校验通过：{packageFamilyName}!App");
        return (packageFamilyName, installLocation);
    }

    private static string ReadBundlePackageName(string bundlePath)
    {
        using var archive = ZipFile.OpenRead(bundlePath);
        var entry = archive.GetEntry("AppxMetadata/AppxBundleManifest.xml")
            ?? throw new InvalidOperationException("应用包缺少 AppxBundleManifest.xml，无法校验注册。");
        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        XNamespace bundleNamespace = "http://schemas.microsoft.com/appx/2013/bundle";
        var name = document.Root?.Element(bundleNamespace + "Identity")?.Attribute("Name")?.Value;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("无法从应用包读取包标识。");
        }

        return name;
    }

    private static void RegisterAddRemoveProgram(string installLocation)
    {
        // winget / 系统「应用和功能」按用户卸载入口：卸载当前用户的 AppX 注册，
        // 证书和旁加载权限保留（其他应用可能共用）。
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(UninstallRegistryPath, writable: true);
            if (key == null)
            {
                return;
            }

            // 卸载命令之后会由 64 位进程（设置/应用和功能、winget）执行，
            // 这里必须用 System32 而不是 32 位进程专用的 Sysnative。
            var powershellPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            var uninstallCommand =
                $"\"{powershellPath}\" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command " +
                "\"Get-AppxPackage -Name 'CX-Work-CX-RAI-RICK' | Remove-AppxPackage\"";

            key.SetValue("DisplayName", "CX RAI", RegistryValueKind.String);
            key.SetValue("Publisher", "MasterTea", RegistryValueKind.String);
            key.SetValue("DisplayVersion", GetInstallerVersion(), RegistryValueKind.String);
            key.SetValue("ProductCode", "CX-Work-CX-RAI-RICK", RegistryValueKind.String);
            key.SetValue("UninstallString", uninstallCommand, RegistryValueKind.String);
            key.SetValue("QuietUninstallString", uninstallCommand, RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            // winget 安装校验需要能定位应用主程序：写入安装目录与主程序/图标路径。
            if (!string.IsNullOrWhiteSpace(installLocation))
            {
                key.SetValue("InstallLocation", installLocation, RegistryValueKind.String);
                var executablePath = Path.Combine(installLocation, "CX RAI.exe");
                if (File.Exists(executablePath))
                {
                    key.SetValue("DisplayIcon", executablePath + ",0", RegistryValueKind.String);
                }
            }
        }
        catch
        {
            // 卸载入口只是加分项，写不进去不影响安装本身。
        }
    }

    private static string GetInstallerVersion()
    {
        var version = typeof(InstallerCore).Assembly.GetName().Version;
        return version == null ? "1.0.0.0" : version.ToString();
    }

    private static ProcessStartInfo PowerShellStartInfo(string script)
    {
        var powershellPath = GetWindowsPowerShellPath();
        var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var startInfo = new ProcessStartInfo
        {
            FileName = powershellPath,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encodedScript);
        return startInfo;
    }

    private static string RunWindowsPowerShell(string script, string failureMessage)
    {
        var startInfo = PowerShellStartInfo(script);
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 Windows PowerShell。");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(outputTask, errorTask);

        if (process.ExitCode != 0)
        {
            var details = string.Join(
                Environment.NewLine,
                new[] { errorTask.Result.Trim(), outputTask.Result.Trim() }.Where(text => !string.IsNullOrWhiteSpace(text)));
            throw new InvalidOperationException($"{failureMessage}（退出码 {process.ExitCode}）。{Environment.NewLine}{details}");
        }

        return outputTask.Result;
    }

    private static string GetWindowsPowerShellPath()
    {
        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var systemDirectory = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
            ? Path.Combine(windowsDirectory, "Sysnative")
            : Path.Combine(windowsDirectory, "System32");

        var powershellPath = Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershellPath))
        {
            throw new FileNotFoundException("找不到 Windows PowerShell，无法安装 AppX。", powershellPath);
        }

        return powershellPath;
    }

    private static string QuotePowerShell(string value)
    {
        return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }
}
