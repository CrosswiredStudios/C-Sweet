# Validate the regression evidence for one release candidate. This does not authorize deployment.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateCount(3,3)][string[]]$LiveRun,
    [Parameter(Mandatory)][string]$WorkflowResults,
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$RehearsalReport,
    [Parameter(Mandatory)][string]$Packages,
    [ValidateRange(1,16)][int]$Shards = 1,
    [string]$Trials
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) { throw 'Use a new report path to preserve previous observations.' }
$executions = [Collections.Generic.HashSet[string]]::new()
$targets = [Collections.Generic.HashSet[string]]::new()
$frozen = [Collections.Generic.HashSet[string]]::new()
$attempts = foreach ($dir in $LiveRun) {
    & (Join-Path $PSScriptRoot 'Test-OrchestrationLive.ps1') -VerifyReports $dir
    $key = (Get-FileHash -LiteralPath (Join-Path $dir 'candidate.json')).Hash
    [void]$frozen.Add($key)
    $candidate = Get-Content -LiteralPath (Join-Path $dir 'candidate.json') -Raw | ConvertFrom-Json
    $deployment = Get-Content -LiteralPath (Join-Path $dir 'deployment.json') -Raw | ConvertFrom-Json
    if (!$targets.Add($deployment.target)) { throw 'Reused deployment evidence.' }
    $durations = [ordered]@{}
    foreach ($suite in 'qa','sdk','workflow') {
        [xml]$report = Get-Content -LiteralPath (Join-Path $dir "$suite.trx") -Raw
        foreach ($case in $report.TestRun.Results.UnitTestResult) {
            if (!$executions.Add($case.executionId)) { throw 'Reused test execution.' }
            $durations[$case.testName] = [timespan]::Parse($case.duration).TotalSeconds
        }
    }
    [ordered]@{ candidate = $key; model = $candidate.model; target = $deployment.target; seconds = $durations }
}
if ($executions.Count -ne 93 -or $frozen.Count -ne 1) {
    throw 'Three complete runs on identical test inputs and assemblies are required.'
}
& (Join-Path $PSScriptRoot 'Test-OrchestrationWorkflow.ps1') -Verify -Shards $Shards -Results $WorkflowResults `
    -WorkflowBuild (Join-Path $LiveRun[0] 'bin-workflow')

$counts = [ordered]@{}
foreach ($suite in 'starter','first-contact','CSweet.UnitTests','CSweet.GameRoleWorkflow.Tests','CSweet.DeliveryWorkflow.Tests') {
    [xml]$report = Get-Content -LiteralPath (Join-Path $Baseline "$suite.trx") -Raw
    $summary = $report.TestRun.ResultSummary
    $cases = @($report.TestRun.Results.UnitTestResult)
    if ($summary.outcome -ne 'Completed' -or !$cases.Count -or $summary.Counters.passed -ne $cases.Count -or
        $summary.Counters.total -ne $cases.Count -or @($cases | Where-Object outcome -ne 'Passed').Count) {
        throw "Incomplete deterministic report for $suite."
    }
    if ($suite -eq 'CSweet.UnitTests' -and !$cases.Where({$_.testName.Contains('ComputePostgresTests.')})) {
        throw 'PostgreSQL evidence is required.'
    }
    $counts[$suite] = $cases.Count
}
if ($counts.starter -lt 9 -or $counts.'first-contact' -lt 3 -or $counts.'CSweet.UnitTests' -lt 1237 -or
    $counts.'CSweet.GameRoleWorkflow.Tests' -lt 126 -or $counts.'CSweet.DeliveryWorkflow.Tests' -lt 48) {
    throw 'Missing baseline scenarios.'
}
# Verify the independent rollback rehearsal and the actual workflow binaries, not just test totals.
[xml]$rehearsal = Get-Content -LiteralPath $RehearsalReport -Raw
$restore = @($rehearsal.TestRun.Results.UnitTestResult)
if ($restore.Count -ne 1 -or $restore[0].outcome -ne 'Passed' -or
    $rehearsal.TestRun.ResultSummary.outcome -ne 'Completed' -or
    $restore[0].testName -cne 'CSweet.Orchestration.Preview.Tests.AdoptionRehearsalTests.Restore_retains_owner_choice_work_and_receipts_and_replay_does_not_publish_twice') {
    throw 'Missing restore and replay exercise.'
}
$bin = Join-Path $LiveRun[0] 'bin-workflow'
$gameHash = Get-Content -LiteralPath (Join-Path $Baseline 'CSweet.GameRoleWorkflow.Tests.sha256')
if ($gameHash -ne (Get-FileHash -LiteralPath (Join-Path $bin 'CSweet.GameRoleWorkflow.Tests.dll')).Hash) {
    throw 'The baseline and live game workflows differ.'
}
$inventory = Get-Content -LiteralPath (Join-Path $Baseline 'agent-contracts.json') -Raw | ConvertFrom-Json
$offers = @($inventory.offers | Where-Object { $_ } | Sort-Object -Unique)
if (!$offers.Count) { throw 'Missing first-contact inventory.' }

# Validate internal package metadata and the release set for these actual consumers.
$packagesByName = [ordered]@{}
foreach ($name in 'CSweet.Agent.SDK','CSweet.Agent.Testing','CSweet.Agent.Producer.VideoGame',
                  'CSweet.Agent.TechnicalDirector.VideoGame','CSweet.Agent.QA.VideoGame') {
    $assembly = Join-Path $bin "$name.dll"
    $version = [Reflection.AssemblyName]::GetAssemblyName($assembly).Version.ToString(3)
    $path = (Resolve-Path -LiteralPath (Join-Path $Packages "$name.$version.nupkg")).Path
    $zip = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        $entry = $zip.GetEntry("$name.nuspec")
        if (!$entry) { throw "Missing metadata for $name" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { [xml]$metadata = $reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($metadata.package.metadata.id -cne $name -or $metadata.package.metadata.version -ne $version) {
            throw "Wrong release metadata in $path"
        }
        $asset = $zip.GetEntry("lib/net10.0/$name.dll")
        if (!$asset) { throw "No .NET 10 assembly found in $path" }
        $stream = $asset.Open()
        try { $packaged = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
        # The workflow uses a project-built SDK. Cross-check both independent package consumers.
        $expectedPaths = if ($name -in 'CSweet.Agent.SDK','CSweet.Agent.Testing') {
            (Join-Path $LiveRun[0] "bin-qa/$name.dll")
            (Join-Path $Baseline "BrickObserver/tests/BrickObserver.Tests/bin/Release/net10.0/$name.dll")
        } else {
            $assembly
        }
        foreach ($file in $expectedPaths) {
            if ((Get-FileHash -LiteralPath $file).Hash -ne $packaged) { throw "Packaged binary differs from $file." }
        }
        $packagesByName[$name] = [ordered]@{ version = $version; digest = (Get-FileHash -LiteralPath $path).Hash }
    } finally { $zip.Dispose() }
}
$packageSet = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
    [Text.Encoding]::UTF8.GetBytes(($packagesByName | ConvertTo-Json -Compress -Depth 4))))
$profiles = (Get-FileHash -LiteralPath (Join-Path $Baseline 'agent-contracts.json')).Hash
$portfolio = $null
if ($Trials) {
    $json = & python -B (Join-Path $PSScriptRoot 'orchestration_trials.py') report $Trials
    if ($LASTEXITCODE -notin 0,1) { throw 'Could not verify the registered trial ledger.' }
    $portfolio = $json | ConvertFrom-Json
    $registered = Get-Content -LiteralPath (Join-Path $Trials 'plan.json') -Raw | ConvertFrom-Json
    if ((Compare-Object $offers @($registered.config.interactions) -CaseSensitive) -or
        $registered.config.release.assemblies -ne $candidate.inputs -or
        $registered.config.release.packages -ne $packageSet -or
        $registered.config.release.profiles -ne $profiles -or
        $candidate.model -cnotin @($registered.config.models.A.revision,$registered.config.models.B.revision)) {
        throw 'The portfolio and the regression series refer to different releases or models.'
    }
}
$status = if ($portfolio.verified) { 'review-required' } else { 'hold' }
[ordered]@{
    status = $status
    regression = 'passed'
    baseline = $counts
    restore = $restore[0].testName
    packages = $packagesByName
    release = [ordered]@{ assemblies = $candidate.inputs.ToLowerInvariant(); packages = $packageSet.ToLowerInvariant(); profiles = $profiles.ToLowerInvariant() }
    portfolioStatus = if ($Trials) { 'submitted' } else { 'missing' }
    offers = $offers
    executedLiveChecks = $executions.Count
    live = $attempts
    workflowSkipped = @(Get-Content -LiteralPath (Join-Path $WorkflowResults 'skipped.txt'))
    portfolio = $portfolio
} | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $Output -Encoding utf8
Write-Host "Regression checks passed. Adoption status is $status."
if ($status -eq 'hold') { throw 'Portfolio incomplete. See the report for missing or unverified evidence.' }
