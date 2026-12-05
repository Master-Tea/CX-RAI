function Read-PassingRegressionEvidence {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$ExpectedCount = 0
    )

    $json = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $Path).Path)
    if (-not $json.TrimStart().StartsWith('[')) { throw 'Regression evidence must be a JSON array' }
    # Direct input avoids PowerShell 5.1 pipeline wrapping an entire JSON array as one record.
    $parsed = ConvertFrom-Json -InputObject $json -ErrorAction Stop
    $records = @($parsed)
    if ($records.Count -eq 0 -or $null -eq $parsed) { throw 'Regression evidence cannot be empty' }
    if ($ExpectedCount -gt 0 -and $records.Count -ne $ExpectedCount) {
        throw "Expected $ExpectedCount regressions, found $($records.Count)"
    }

    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($record in $records) {
        if ($null -eq $record -or $record -isnot [pscustomobject] -or
            $record.Test -isnot [string] -or [string]::IsNullOrWhiteSpace($record.Test)) {
            throw 'Every regression requires a nonempty Test name'
        }
        if (-not $names.Add($record.Test)) { throw "Duplicate regression: $($record.Test)" }
        if ($record.Passed -isnot [bool] -or $record.Passed -ne $true) {
            throw "Regression is missing a boolean PASS or failed: $($record.Test)"
        }
    }
    [pscustomobject]@{ Passed = $records.Count; Total = $records.Count; Records = $records }
}
