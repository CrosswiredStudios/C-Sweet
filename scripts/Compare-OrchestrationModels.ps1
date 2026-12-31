# Compare outcomes and wall time on two serially served models. A green sample is not a T12 delivery.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateCount(3,3)][string[]]$First,
    [Parameter(Mandatory)][ValidateCount(3,3)][string[]]$Second,
    [Parameter(Mandatory)][string]$Output
)

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) { throw 'Preserve the prior comparison. Choose a new report path.' }
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$fingerprints = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$models = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$comparison = foreach ($series in @(@{ runs = $First }, @{ runs = $Second })) {
    $times = @{}
    $samples = foreach ($directory in $series.runs) {
        & (Join-Path $PSScriptRoot 'Test-OrchestrationLive.ps1') -VerifyReports $directory
        $file = Join-Path $directory 'candidate.json'
        $candidate = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        $model = $candidate.model
        $candidate.PSObject.Properties.Remove('model')
        [void]$fingerprints.Add(($candidate | ConvertTo-Json -Depth 8 -Compress))
        $target = (Get-Content -LiteralPath (Join-Path $directory 'deployment.json') -Raw | ConvertFrom-Json).target
        if (!$target -or !$seen.Add($target)) { throw 'Deployment evidence was missing or reused.' }
        foreach ($suite in 'qa','sdk','workflow') {
            [xml]$trx = Get-Content -LiteralPath (Join-Path $directory "$suite.trx") -Raw
            foreach ($result in $trx.TestRun.Results.UnitTestResult) {
                if (!$seen.Add($result.executionId)) { throw 'The same execution cannot count twice.' }
                $name = [string]$result.testName
                if (!$times.ContainsKey($name)) { $times[$name] = @() }
                $times[$name] += [timespan]::Parse($result.duration).TotalSeconds
            }
        }
        [ordered]@{ model = $model; run = (Split-Path $directory -Leaf); target = $target; identity = (Get-FileHash $file).Hash }
    }
    if (@($samples.identity | Sort-Object -Unique).Count -ne 1 -or !$models.Add($model)) {
        throw 'Use three runs of one candidate for each of two distinct models.'
    }
    $summary = [ordered]@{}
    foreach ($case in $times.Keys | Sort-Object) {
        $values = @($times[$case] | Sort-Object)
        if ($values.Count -ne 3) { throw "Missing replicate for $case" }
        $summary[$case] = [ordered]@{ medianSeconds = $values[1]; worstSeconds = $values[2] }
    }
    [ordered]@{ model = $model; runs = $samples; cases = $summary }
}
if ($fingerprints.Count -ne 1 -or $comparison[0].cases.Count -ne 31 -or
    (Compare-Object @($comparison[0].cases.Keys) @($comparison[1].cases.Keys) -CaseSensitive)) {
    throw 'The paired test inputs, runner, deployment exercise or cases differ.'
}
[ordered]@{
    scope = 'isolated production-agent regressions'
    portfolioVerified = $false
    results = $comparison
} | ConvertTo-Json -Depth 9 | Set-Content -LiteralPath $Output -Encoding utf8
