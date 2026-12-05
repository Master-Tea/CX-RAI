$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$service = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/BackgroundPersonalizationService.cs')
$start = $service.IndexOf('private static byte[] BlurImagePixels(')
$end = $service.IndexOf('private static void InvalidateImageSource(', $start)
if ($start -lt 0 -or $end -lt 0) { throw 'Cannot extract production background blur algorithm' }
$blur = $service.Substring($start, $end - $start).Replace('private static byte[] BlurImagePixels(', 'public static byte[] BlurImagePixels(')
$driver = @'
using System;
public static class ProductionBackgroundBlur {
'@ + $blur + @'
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    public static void Main() {
        byte[] sharp = { 0,0,0,255, 255,255,255,255, 0,0,0,255 };
        byte[] unchanged = BlurImagePixels(sharp, 3, 1, 0);
        for (int i = 0; i < sharp.Length; i++)
            Assert(unchanged[i] == sharp[i], "Zero blur changed the original pixels");

        byte[] blurred = BlurImagePixels(sharp, 3, 1, 1);
        for (int pixel = 0; pixel < 3; pixel++) {
            int offset = pixel * 4;
            Assert(blurred[offset] == 85 && blurred[offset + 1] == 85 && blurred[offset + 2] == 85,
                "Box blur did not smooth the sharp edge");
            Assert(blurred[offset + 3] == 255, "Opaque alpha changed during blur");
        }
        Assert(sharp[4] == 255, "Blur modified the source pixel buffer");
        Console.WriteLine("PASS: production background blur preserves radius zero, smooths edges and keeps source data intact");
    }
}
'@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
if (-not $vs) { throw 'Visual Studio installation not found' }
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'Roslyn compiler missing' }
$work = Join-Path $env:TEMP ('cxrai-background-blur-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $work)
$codeFile = Join-Path $work 'BackgroundBlurRegression.cs'
$exe = Join-Path $work 'BackgroundBlurRegression.exe'
[IO.File]::WriteAllText($codeFile, $driver, [Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe "/out:$exe" $codeFile
if ($LASTEXITCODE -ne 0) { throw 'Cannot compile production background blur algorithm' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Production background blur regression failed' }
