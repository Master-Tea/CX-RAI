$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseEvidence.ps1')
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('cxrai-evidence-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporary | Out-Null
try {
    $path = Join-Path $temporary 'results.json'
    $utf8 = [Text.UTF8Encoding]::new($false)
    $valid = '[{"Test":"one","Passed":true},{"Test":"two","Passed":true}]'
    [IO.File]::WriteAllText($path, $valid, $utf8)
    $summary = Read-PassingRegressionEvidence -Path $path -ExpectedCount 2
    if ($summary.Total -ne 2 -or $summary.Passed -ne 2 -or $summary.Records.Count -ne 2) {
        throw 'PowerShell JSON array enumeration produced an incorrect count'
    }
    [IO.File]::WriteAllText($path, '[{"Test":"single","Passed":true}]', $utf8)
    if ((Read-PassingRegressionEvidence -Path $path -ExpectedCount 1).Total -ne 1) { throw 'Singleton array failed' }

    $invalid = @(
        '[{"Test":"one","Passed":true},{"Test":"two","Passed":false}]',
        '[{"Test":"one","Passed":true},{"Test":"two"}]',
        '[{"Test":"one","Passed":"true"}]',
        '[{"Test":"one","Passed":1}]',
        '[{"Test":"one","Passed":null}]',
        '[{"Test":"one","Passed":true},{"Test":"ONE","Passed":true}]',
        '[{"Test":" ","Passed":true}]', '[null]', '[true]',
        '[[{"Test":"nested","Passed":true}]]',
        '[]', 'null', '{}', '{"Test":"not-array","Passed":true}', '[invalid'
    )
    foreach ($fixture in $invalid) {
        [IO.File]::WriteAllText($path, $fixture, $utf8)
        $rejected = $false
        try { Read-PassingRegressionEvidence -Path $path | Out-Null } catch { $rejected = $true }
        if (-not $rejected) { throw "Invalid evidence was accepted: $fixture" }
    }
    [IO.File]::WriteAllText($path, $valid, $utf8)
    $rejected = $false
    try { Read-PassingRegressionEvidence -Path $path -ExpectedCount 19 | Out-Null } catch { $rejected = $true }
    if (-not $rejected) { throw 'Unexpected record count was accepted' }
    'PASS: exact JSON array counts, boolean-only success, mixed failures, schema, uniqueness and negative evidence fixtures'
} finally {
    Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $temporary
}
