$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$workflow = [IO.File]::ReadAllText((Join-Path $root '.github/workflows/native-regression.yml'))
$scripts = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*Regression.ps1' -File)
foreach ($script in $scripts) {
    $name = [regex]::Escape($script.BaseName)
    $pattern = "(?:Tests[/\\]|['`"]){0}(?:\.ps1|['`"])(?=\s|$|[,\)])" -f $name
    if ($workflow -notmatch $pattern) {
        throw "Regression is absent from CI: $($script.Name)"
    }
}
"PASS: all $($scripts.Count) regression entry points are explicitly included in Native regression"
