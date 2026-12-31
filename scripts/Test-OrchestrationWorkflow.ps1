# Run the game CI filter from a single frozen test directory, optionally in independent processes.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$WorkflowBuild,
    [Parameter(Mandatory)][string]$Results,
    [ValidateRange(1,16)][int]$Shards = 1,
    [int]$Shard = 0,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$assembly = (Resolve-Path -LiteralPath (Join-Path $WorkflowBuild 'CSweet.GameRoleWorkflow.Tests.dll')).Path
if ($Shard -lt 0 -or $Shard -ge $Shards) { throw 'Shard must be between zero and the shard count minus one.' }
if (!$Verify) { New-Item -ItemType Directory -Force -Path $Results | Out-Null }
$scope = 'FullyQualifiedName~FreshTeamSprintJourneyTests|FullyQualifiedName~PipelineWaitJourneyTests'
$discovery = & dotnet test $assembly --list-tests --filter $scope
if ($LASTEXITCODE) { throw 'Game journey discovery failed.' }
$names = @($discovery | Where-Object { $_ -match '^\s+CSweet\.GameRoleWorkflow\.Tests\.' } | ForEach-Object { $_.Trim() })
if ($names.Count -lt 309) { throw "Expected at least 309 cases in the P9 workflow suite. Discovered $($names.Count)." }
$methods = @($names | Group-Object { $_.Split('(')[0] } | Sort-Object -Property @{Expression='Count';Descending=$true}, Name)
$groups = @(for ($s = 0; $s -lt $Shards; $s++) {
    [pscustomobject]@{ number = $s; total = 0; methods = @() }
})
foreach ($method in $methods) {
    $next = $groups | Sort-Object total,number | Select-Object -First 1
    $next.total += $method.Count
    $next.methods += $method.Name
}

function Get-WorkflowDigest {
    # A run is comparable only if every production assembly is unchanged.
    $list = Get-ChildItem -LiteralPath $WorkflowBuild -File -Filter 'CSweet*.dll' | Sort-Object Name
    foreach ($file in $list) { "$((Get-FileHash -LiteralPath $file.FullName).Hash)  $($file.Name)" }
}

if (!$Verify) {
    $base = "workflow-$Shard"
    $file = Join-Path $Results "$base.sha256"
    $stamp = Get-WorkflowDigest
    if ((Test-Path -LiteralPath $file) -or (Test-Path -LiteralPath (Join-Path $Results "$base.trx"))) {
        throw 'Use a new results directory for another attempt.'
    }
    $stamp | Set-Content -LiteralPath $file
    $filter = ($groups[$Shard].methods | ForEach-Object { "FullyQualifiedName=$_" }) -join '|'
    Write-Host "Shard $Shard of $Shards expects $($groups[$Shard].total) cases."
    & dotnet test $assembly --filter $filter --results-directory $Results --logger "trx;LogFileName=$base.trx"
    if ($LASTEXITCODE) { throw "Workflow shard $Shard failed." }
    if (Compare-Object $stamp (Get-WorkflowDigest)) { throw 'Workflow assemblies changed during testing.' }
    return
}

$expected = Get-WorkflowDigest
$resultsByName = @{}
$executions = [Collections.Generic.HashSet[string]]::new()
foreach ($group in $groups) {
    $base = "workflow-$($group.number)"
    if (Compare-Object $expected (Get-Content -LiteralPath (Join-Path $Results "$base.sha256"))) {
        throw "Different assemblies for $base."
    }
    [xml]$trx = Get-Content -LiteralPath (Join-Path $Results "$base.trx") -Raw
    $cases = @($trx.TestRun.Results.UnitTestResult)
    if ($trx.TestRun.ResultSummary.outcome -ne 'Completed' -or $cases.Count -ne $group.total) {
        throw "Incomplete workflow shard $base."
    }
    foreach ($case in $cases) {
        if (!$case.executionId -or !$executions.Add($case.executionId) -or $resultsByName.ContainsKey($case.testName) -or
            $case.testName.Split('(')[0] -notin $group.methods -or $case.outcome -notin 'Passed','NotExecuted') {
            throw "Unexpected, failed or repeated case $($case.testName)"
        }
        $resultsByName[$case.testName] = $case.outcome
    }
}
if (Compare-Object $names @($resultsByName.Keys) -CaseSensitive) { throw 'Discovery and execution differ.' }
$missing = @($names | Where-Object { $resultsByName[$_] -eq 'NotExecuted' })
$missing | Set-Content -LiteralPath (Join-Path $Results 'skipped.txt')
$optIn = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'orchestration-opt-in.txt')
$unexpected = @($missing | Where-Object {
    $_.Split('(')[0].Substring('CSweet.GameRoleWorkflow.Tests.'.Length) -cnotin $optIn
})
if ($unexpected.Count -or $missing.Count -gt $optIn.Count -or $names.Count - $missing.Count -lt 255) {
    throw 'Unexpected loss of mandatory game coverage. Inspect skipped.txt.'
}
Write-Host "$($names.Count - $missing.Count) game cases passed. $($missing.Count) opt-in cases were not executed by this run."
