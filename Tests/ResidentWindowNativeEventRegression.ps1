$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class NativeResidentQaRead {
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
}
'@
$taskRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$taskQa = Join-Path $env:TEMP ('cxrai-native-events-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($taskQa)
$taskFixtureSource = @'
using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
class Fixture : Form {
 [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int command);
 string root;int next=1;Timer timer=new Timer();DateTime start=DateTime.UtcNow;
 Fixture(string path){root=path;ShowInTaskbar=false;FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;Location=new Point(-30000,-30000);Size=new Size(64,32);timer.Interval=20;timer.Tick+=(s,e)=>{if(DateTime.UtcNow-start>TimeSpan.FromSeconds(30)||File.Exists(Path.Combine(root,"exit"))){Close();return;}string command="show-"+next;if(!File.Exists(Path.Combine(root,command)))return;ShowWindow(Handle,4);File.WriteAllText(Path.Combine(root,"ack-"+command),"");next++;};}
 protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x08000080;return p;}}
 protected override void OnShown(EventArgs e){base.OnShown(e);File.WriteAllText(Path.Combine(root,"window.tmp"),Handle.ToInt64().ToString());File.Move(Path.Combine(root,"window.tmp"),Path.Combine(root,"window.txt"));timer.Start();}
 [STAThread]static void Main(string[] args){Application.Run(new Fixture(args[0]));}
}
'@
$taskVs = & (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe') -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$taskCsc = Join-Path $taskVs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$taskSourcePath = Join-Path $taskQa 'fixture.cs'
$taskFixtureExe = Join-Path $taskQa 'ResidentEventFixture.exe'
[IO.File]::WriteAllText($taskSourcePath, $taskFixtureSource)
& $taskCsc /nologo /target:winexe /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$taskFixtureExe" $taskSourcePath
if ($LASTEXITCODE) { throw 'Native event fixture compilation failed' }
$taskAssembly = [Reflection.Assembly]::LoadFrom((Join-Path $taskRoot 'CXRAIHelper/bin/Release/CXRAIHelper.exe'))
$taskProgram = $taskAssembly.GetType('CXRAIHelper.Program', $true)
$taskFlags = [Reflection.BindingFlags]'Static,NonPublic'
$taskSet = $taskProgram.GetMethod('SetMainWindowResident', $taskFlags)
$taskStart = $taskProgram.GetMethod('StartResidentWindowEvents', $taskFlags)
$taskStop = $taskProgram.GetMethod('StopResidentWindowEvents', $taskFlags)
$taskTimer = $taskProgram.GetField('_residentShellRetry', $taskFlags)
$taskGeneration = $taskProgram.GetField('_residentShellGeneration', $taskFlags)
$taskStateLock = $taskProgram.GetField('ResidentWindowLock', $taskFlags).GetValue($null)
$taskHandle = [IntPtr]::Zero
$taskProcess = $null
$taskResults = [Collections.Generic.List[object]]::new()
try {
    $taskProcess = Start-Process -FilePath $taskFixtureExe -ArgumentList ('"' + $taskQa + '"') -WindowStyle Hidden -PassThru
    $taskDeadline = [DateTime]::UtcNow.AddSeconds(5)
    while (!(Test-Path -LiteralPath (Join-Path $taskQa 'window.txt'))) {
        if ([DateTime]::UtcNow -gt $taskDeadline) { throw 'Fixture did not create its own offscreen window' }
        Start-Sleep -Milliseconds 20
    }
    $taskHandle = [IntPtr]::new([long][IO.File]::ReadAllText((Join-Path $taskQa 'window.txt')))
    [uint32]$taskOwner = 0
    [void][NativeResidentQaRead]::GetWindowThreadProcessId($taskHandle, [ref]$taskOwner)
    if ($taskOwner -ne $taskProcess.Id) { throw 'Fixture HWND owner mismatch' }
    $taskSet.Invoke($null, @($true, $taskHandle.ToInt64(), $taskProcess.Id)) | Out-Null
    $taskStart.Invoke($null, @()) | Out-Null
    if ($taskProgram.GetField('_residentEventHook', $taskFlags).GetValue($null) -eq [IntPtr]::Zero) { throw 'Native WinEvent hook registration failed' }
    for ($taskIndex = 1; $taskIndex -le 5; $taskIndex++) {
        # Disable every existing retry and fence its queued callbacks. A hidden
        # window in this round must therefore be caused by the real WinEvent.
        [Threading.Monitor]::Enter($taskStateLock)
        try {
            $taskRetry = $taskTimer.GetValue($null)
            if ($taskRetry) { $taskRetry.Dispose() }
            $taskGeneration.SetValue($null, [int]($taskGeneration.GetValue($null) + 1))
        }
        finally { [Threading.Monitor]::Exit($taskStateLock) }
        $taskCommand = 'show-' + $taskIndex
        [IO.File]::WriteAllText((Join-Path $taskQa $taskCommand), '')
        $taskWatch = [Diagnostics.Stopwatch]::StartNew()
        $taskAcknowledged = $false
        do {
            [Windows.Forms.Application]::DoEvents()
            $taskAcknowledged = Test-Path -LiteralPath (Join-Path $taskQa ('ack-' + $taskCommand))
            if ($taskAcknowledged -and ![NativeResidentQaRead]::IsWindowVisible($taskHandle)) { break }
            Start-Sleep -Milliseconds 10
        } while ($taskWatch.ElapsedMilliseconds -lt 1500)
        if (!$taskAcknowledged -or [NativeResidentQaRead]::IsWindowVisible($taskHandle)) { throw 'Native SHOW event did not hide its exact resident window without a polling timer' }
        $taskResults.Add([pscustomobject]@{ Round = $taskIndex; HiddenByNativeEvent = $true; ObservedMilliseconds = $taskWatch.ElapsedMilliseconds })
    }
    $taskSet.Invoke($null, @($false, [long]0, $taskProcess.Id)) | Out-Null
    $taskDeadline = [DateTime]::UtcNow.AddMilliseconds(500)
    while ([DateTime]::UtcNow -lt $taskDeadline) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 10 }
    if (![NativeResidentQaRead]::IsWindowVisible($taskHandle)) { throw 'Queued native event hid the explicitly reopened fixture window' }
}
finally {
    $taskStop.Invoke($null, @()) | Out-Null
    $taskRetry = $taskTimer.GetValue($null)
    if ($taskRetry) { $taskRetry.Dispose() }
    $taskGeneration.SetValue($null, [int]($taskGeneration.GetValue($null) + 1))
    if ($taskProcess) {
        [IO.File]::WriteAllText((Join-Path $taskQa 'exit'), '')
        if (!$taskProcess.WaitForExit(2000)) {
            $taskProcess.Refresh()
            if ($taskProcess.MainModule.FileName -ne $taskFixtureExe) { throw 'Refusing cleanup of an unrelated process' }
            $taskProcess.Kill()
        }
    }
}
$taskReport = [pscustomobject]@{ Passed = $true; NativeWinEventRounds = $taskResults.Count; PollingDisabledBeforeEachRound = $true; ReopenSurvivedQueuedEvents = $true; Samples = $taskResults.ToArray(); Scope = 'Actual compiled production controller, Win32 windows in an isolated offscreen process, native out-of-context WinEvent delivery and message pump; no installed Helper or tray is changed' }
[IO.File]::WriteAllText((Join-Path $taskQa 'report.json'), (ConvertTo-Json -InputObject $taskReport -Depth 8), [Text.UTF8Encoding]::new($false))
$taskReport | ConvertTo-Json -Depth 8
