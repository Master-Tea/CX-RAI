[CmdletBinding()]
param([string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path $PSScriptRoot -Parent
if (-not $CompilerPath) {
    $taskVswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    $taskVs = & $taskVswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
    if (-not $taskVs) { throw 'Visual Studio MSBuild installation not found' }
    $CompilerPath = Join-Path $taskVs 'MSBuild/Current/Bin/Roslyn/csc.exe'
}
if (-not (Test-Path -LiteralPath $CompilerPath)) { throw "Roslyn compiler missing: $CompilerPath" }
$taskWork = Join-Path ([IO.Path]::GetTempPath()) ('cxrai-ui-style-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($taskWork)
$taskConfigSource = Get-Content -LiteralPath (Join-Path $taskRoot 'CX RAI/Models/ServerConfig.cs') -Encoding UTF8 -Raw
$taskMethods = [regex]::Match($taskConfigSource, '(?s)        public static string GetUiStylePreference\(\).*?(?=        public static bool GetWindows11VisualEffectsEnabled\()').Value
if (-not $taskMethods) { throw 'Production style persistence methods not found' }
$taskDriver = @'
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CX_RAI.Services;
using CX_RAI.Models;

namespace Windows.Storage
{
    public sealed class SettingValues : Dictionary<string, object>
    {
        public new object this[string key]
        {
            get { object value; return TryGetValue(key, out value) ? value : null; }
            set { base[key] = value; }
        }
    }
    public sealed class LocalSettings { public SettingValues Values = new SettingValues(); }
    public sealed class ApplicationData
    {
        public static readonly ApplicationData Current = new ApplicationData();
        public readonly LocalSettings LocalSettings = new LocalSettings();
    }
}
namespace CX_RAI.Services
{
    public static class DeviceCompatibilityService { public static bool IsWindows11; }
}
namespace CX_RAI.Models
{
    using Windows.Storage;
    public static class ServerConfig
    {
        private const string UiStylePreferenceKey = "RAI_UiStylePreference";
        private const string Windows11VisualEffectsEnabledKey = "RAI_Windows11VisualEffectsEnabled";
        private static readonly object UiStylePreferenceLock = new object();
__PRODUCTION_METHODS__
    }
}
internal static class UiStyleRunner
{
    private static int assertions;
    private static void Assert(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }
    private static void CheckPolicy()
    {
        Assert(UiStylePolicy.MigratePreference(null, true, false) == "mdl2", "Explicit legacy opt-out was lost");
        Assert(UiStylePolicy.MigratePreference(null, false, false) == "mdl2", "Win10 defaults to MDL2");
        Assert(UiStylePolicy.MigratePreference("system", true, false) == "system", "Explicit new preference must win over legacy");
        Assert(UiStylePolicy.MigratePreference("current", true, false) == "current", "New current preference must win over legacy false");
        Assert(UiStylePolicy.MigratePreference("bad", true, false) == "mdl2", "Corrupt new preference must retain legacy opt-out");
        Assert(UiStylePolicy.NormalizePreference("current", false) == "mdl2", "Unsupported current style must fall back to MDL2");
        Assert(UiStylePolicy.NormalizePreference(null, true) == "mdl2", "Missing preferences must use Win10 style");
        foreach (string preference in new[] { "system", "mdl2", "current", "bad", null })
        {
            Assert(UiStylePolicy.UsesMdl2(preference, false), "Win10/Mobile/unknown profile must always use MDL2");
            Assert(UiStylePolicy.UsesMdl2(preference, true) == (!UiStylePolicy.IsValidPreference(preference) || preference == "mdl2"), "Win11 preference resolution mismatch");
        }
    }
    private static int Main(string[] args)
    {
        CheckPolicy();
        string scenario = args[0];
        bool windows11 = scenario != "win10" && scenario != "unknown" && scenario != "unsupported";
        DeviceCompatibilityService.IsWindows11 = windows11;
        var values = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
        if (scenario == "legacy-off" || scenario == "new-system" || scenario == "new-current" || scenario == "corrupt" || scenario == "unknown")
            values["RAI_Windows11VisualEffectsEnabled"] = false;
        if (scenario == "legacy-on") values["RAI_Windows11VisualEffectsEnabled"] = true;
        if (scenario == "new-system") values["RAI_UiStylePreference"] = "system";
        if (scenario == "new-current" || scenario == "unsupported") values["RAI_UiStylePreference"] = "current";
        if (scenario == "corrupt") values["RAI_UiStylePreference"] = "bad";
        string expected = scenario == "new-current" ? "current" : scenario == "new-system" ? "system" : "mdl2";
        bool expectedMdl2 = !windows11 || expected == "mdl2";
        UiStyleService.Initialize();
        Assert(UiStyleService.GetPreference() == expected, "Persistence migration mismatch: " + scenario);
        Assert((string)values["RAI_UiStylePreference"] == expected, "Migration must persist its result");
        values["RAI_Windows11VisualEffectsEnabled"] = expected != "mdl2" ? (object)false : true;
        Assert(UiStyleService.GetPreference() == expected, "Legacy changes must not migrate twice");
        Assert(UiStyleService.IsMdl2 == expectedMdl2 && UiStyleService.IsCurrent != expectedMdl2, "Startup profile mismatch");
        Assert(!UiStyleService.PreferenceRequiresRestart, "Initial preference cannot require a restart");
        string next = windows11 && expectedMdl2 ? "current" : "mdl2";
        UiStyleService.SetPreference(next);
        Assert(UiStyleService.GetPreference() == next, "Preference was not saved");
        Assert(UiStyleService.IsMdl2 == expectedMdl2, "Saving preference changed a running process");
        Assert(UiStyleService.PreferenceRequiresRestart == windows11, "Restart status mismatch");
        Parallel.For(0, 32, index => { UiStyleService.Initialize(); if (UiStyleService.IsMdl2 != expectedMdl2) throw new Exception("View style drift"); });
        UiStyleService.SetPreference(expected);
        Assert(!UiStyleService.PreferenceRequiresRestart, "Restoring startup style must clear restart status");
        if (!windows11)
        {
            UiStyleService.SetPreference("current");
            Assert(UiStyleService.GetPreference() == "mdl2" && UiStyleService.IsMdl2, "Imported unsupported style escaped fallback");
        }
        Console.WriteLine("PASS: " + scenario + "; assertions=" + assertions);
        return 0;
    }
}
'@
$taskDriver = $taskDriver.Replace('__PRODUCTION_METHODS__', $taskMethods)
$taskDriverPath = Join-Path $taskWork 'UiStyleRunner.cs'
[IO.File]::WriteAllText($taskDriverPath, $taskDriver, [Text.UTF8Encoding]::new($false))
$taskExecutable = Join-Path $taskWork 'UiStylePolicyRegression.exe'
& $CompilerPath /nologo /target:exe /langversion:7.3 /warnaserror "/out:$taskExecutable" (Join-Path $taskRoot 'CX RAI/Services/UiStylePolicy.cs') (Join-Path $taskRoot 'CX RAI/Services/UiStyleService.cs') $taskDriverPath
if ($LASTEXITCODE -ne 0) { throw "UI style compilation failed: $taskWork" }
foreach ($taskScenario in @('win10', 'win11', 'legacy-off', 'legacy-on', 'new-system', 'new-current', 'unsupported', 'corrupt', 'unknown')) {
    & $taskExecutable $taskScenario
    if ($LASTEXITCODE -ne 0) { throw "UI style scenario failed: $taskScenario ($taskWork)" }
}
'LIMIT: compiled production policy, service and persistence methods; local-setting/device doubles do not verify compositor or device appearance'
