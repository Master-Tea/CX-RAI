param([string]$QaWindow = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$work = Join-Path $root ('artifacts/native-backdrop-helper/' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$source = @'
using System;
using System.Runtime.InteropServices;
using CXRAIHelper;
class Runner {
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    static void Require(bool value, string message) { if (!value) throw new Exception(message); }
    static int Main(string[] args) {
      try { return Run(args); }
      catch (Exception error) { Console.Error.WriteLine("FAIL: " + error.Message + "; HRESULT=" + error.HResult); return 1; }
    }
    static int Run(string[] args) {
        foreach (string value in new[] { "", "0", "-1", "4294967296", "not-a-window", "1 2" })
            Require(NativeBackdropController.Enable(value, "test_family") != null, "Accepted invalid window: " + value);
        Require(NativeBackdropController.Enable(GetDesktopWindow().ToInt64().ToString(), "test_family") != null, "Accepted a foreign window class");
        if (args.Length == 1) {
            Require(NativeBackdropController.Enable(args[0], "wrong_package_family") == "Backdrop package mismatch", "Did not reject a foreign package");
            string error = NativeBackdropController.Enable(args[0], "CXRAI.NativeBackdrop.QA_9vr0qvqrx116p");
            Require(error == null, "Production Helper native enable failed: " + error);
            Console.WriteLine("PASS: production Helper enabled the offline QA CoreWindow and rejected a mismatched package");
        }
        Console.WriteLine("PASS: compiled production native-backdrop Helper validation");
        return 0;
    }
}
'@
[IO.File]::WriteAllText((Join-Path $work 'Runner.cs'), $source)
& "$vs/MSBuild/Current/Bin/Roslyn/csc.exe" /nologo /target:exe /warnaserror "/out:$work/Runner.exe" (Join-Path $root 'CXRAIHelper/NativeBackdropController.cs') (Join-Path $work 'Runner.cs')
if ($LASTEXITCODE) { throw 'Native backdrop Helper harness compilation failed' }
if ($QaWindow) { & "$work/Runner.exe" $QaWindow } else { & "$work/Runner.exe" }
if ($LASTEXITCODE) { throw 'Native backdrop Helper regression failed' }
