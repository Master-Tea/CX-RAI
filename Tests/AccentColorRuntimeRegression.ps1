$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/AccentColorService.cs')
$start = $source.IndexOf('public static bool TryParseColor(')
$end = $source.IndexOf('private sealed class AccentSyncPayload', $start)
if ($start -lt 0 -or $end -lt 0) { throw 'Cannot extract production accent codec' }
$codec = $source.Substring($start, $end - $start)
$background = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'CX RAI/Services/BackgroundPersonalizationService.cs')
$boundsStart = $background.IndexOf('private static double ClampBrightness(')
$boundsEnd = $background.IndexOf('private static int ClampBlurRadius(', $boundsStart)
$bounds = $background.Substring($boundsStart, $boundsEnd - $boundsStart).Replace('private static double', 'public static double')
$driver = @'
using System;
using System.Globalization;
public struct Color {
    public byte A,R,G,B;
    public static Color FromArgb(byte a, byte r, byte g, byte b) { return new Color { A=a,R=r,G=g,B=b }; }
}
public static class Colors { public static Color Transparent = Color.FromArgb(0,0,0,0), Black = Color.FromArgb(255,0,0,0), White = Color.FromArgb(255,255,255,255); }
public static class ProductionColorCodec {
'@ + $codec + $bounds + @'
    static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    public static void Main() {
        Color c;
        foreach (var hex in new[] { "#0078D7", "#FFB900", "abcdef", "#000000", "#FFFFFF", "#800078D7" }) {
            Assert(TryParseColor(hex, out c), "Valid accent rejected: " + hex);
            var normalized=ToHex(c);
            Color again;
            Assert(TryParseColor(normalized,out again), "Roundtrip rejected");
            Assert(c.R==again.R && c.G==again.G && c.B==again.B, "Roundtrip bytes changed");
        }
        foreach (var hex in new[] { "", "#xyzxyz", "#123", "#123456789", "rgba(0,0,0,1)", "red" })
            Assert(!TryParseColor(hex,out c), "Invalid accent accepted: " + hex);
        Assert(!TryParseColor(null,out c), "Null accent accepted");
        Assert(ClampBrightness(-10)==0 && ClampBrightness(20)==1 && ClampBrightness(.37)==.37 && ClampBrightness(double.NaN)==1, "Brightness bounds incorrect");
        Console.WriteLine("PASS: compiled production RGB codec roundtrip/invalid inputs and actual brightness bounds");
    }
}
'@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'Roslyn compiler missing' }
$work = Join-Path $env:TEMP ('cxrai-color-runtime-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $work)
$codeFile = Join-Path $work 'ActualColorCodec.cs'
$exe = Join-Path $work 'ColorCodecRegression.exe'
[IO.File]::WriteAllText($codeFile, $driver, [Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe "/out:$exe" $codeFile
if ($LASTEXITCODE -ne 0) { throw 'Cannot compile production color codec' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Production color codec runtime regression failed' }
# Non-destructive temp artifacts are retained for inspection.
