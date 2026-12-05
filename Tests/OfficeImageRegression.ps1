$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/OfficialTools.cs'))
$methods = foreach ($name in @('InsertImageAsync','InsertImageIntoPptxAsync','ReadStorageBytesAsync','ReadOfficeBytesAsync','SaveOfficeBytesAsync','CountDocumentImages','ResolveFileAsync','ReadXmlEntry','SaveXmlEntry','AddImageRelationship','ReadZipEntries','RebuildZip','NextPartIndex','GetExtension','Value','Json','AddXmlns','SlideNumber')) {
    $match = [regex]::Match($source, '(?m)^        private static [^\r\n]+\b' + $name + '\(')
    if (!$match.Success) { throw "Production method missing: $name" }
    $open = $source.IndexOf('{', $match.Index); $end = $open + 1; $depth = 1
    while ($depth -gt 0) {
        if ($source[$end] -eq '{') { $depth++ } elseif ($source[$end] -eq '}') { $depth-- }
        $end++
    }
    $source.Substring($match.Index, $end - $match.Index)
}
$driver = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'OfficeImageHarness.cs')).Replace('__PRODUCTION_METHODS__', ($methods -join "`n"))
$work = Join-Path $env:TEMP ('cxrai-office-image-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
Copy-Item -LiteralPath $json -Destination $work
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
[IO.File]::WriteAllText((Join-Path $work 'image.cs'), $driver, [Text.UTF8Encoding]::new($false))
& $csc /nologo /target:exe /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Xml.Linq.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/r:$json" "/out:$work/image.exe" "$work/image.cs" (Join-Path $root 'CX RAI/Services/SafeWorkspacePolicy.cs')
if ($LASTEXITCODE) { throw 'Production Office image methods did not compile' }
& "$work/image.exe" $work
if ($LASTEXITCODE) { throw 'Office image access-denial, persistence or package verification failed' }
