#requires -Version 7.2
[CmdletBinding()]
param(
    [switch]$IncludePostgres,
    [ValidateRange(0, 50000)][int]$Distractors = 1000,
    [ValidateRange(1, 100)][int]$Repetitions = 5,
    [ValidatePattern('^[A-Za-z0-9_-]+$')][string]$Configuration = 'MemoryBaseline',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$run = Join-Path $root ('artifacts/memory-baseline/' + [guid]::NewGuid().ToString('N'))
$previousDatabase = $env:CSWEET_MEMORY_TEST_POSTGRES
$previousResults = $env:CSWEET_MEMORY_CHALLENGE_RESULTS

function Get-MemoryBaselineAssembly([string]$Project) {
    $name = Split-Path $Project -Leaf
    $directory = Join-Path $root $Project
    if (!$NoBuild) {
        # A normal IDE restore may resolve project references. Keep the baseline's package
        # assets separate even when a developer is building another configuration.
        $restoreProps = Join-Path $PSScriptRoot 'MemoryBaseline.props'
        $options = @('-p:UseLocalCSweetMemory=false', "-p:CustomBeforeDirectoryBuildProps=$restoreProps")
        dotnet build "$directory/$name.csproj" -c $Configuration -m:1 -v:q @options | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Build failed for $name" }
    }
    return (Resolve-Path -LiteralPath "$directory/bin/$Configuration/net10.0/$name.dll").Path
}

function Invoke-MemoryBaselineTests([string]$Assembly, [string]$Group, [hashtable]$Cases = @{}) {
    $selection = @()
    if ($Cases.Count) {
        $filter = ($Cases.Keys | ForEach-Object { "FullyQualifiedName~.$_" }) -join '|'
        $selection = @('--filter', $filter)
    }
    dotnet test $Assembly @selection --results-directory $run --logger "trx;LogFileName=$Group.trx" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Group test execution failed" }
    [xml]$trx = Get-Content -LiteralPath "$run/$Group.trx" -Raw
    $results = @($trx.TestRun.Results.UnitTestResult)
    if (!$results.Count -or @($results | Where-Object outcome -ne 'Passed').Count) {
        throw "$Group has missing, skipped or failed cases"
    }
    foreach ($method in $Cases.Keys) {
        $matchesFound = @($results | Where-Object { ($_.testName -split '\(')[0].EndsWith(".$method") })
        if ($matchesFound.Count -ne $Cases[$method]) { throw "Unexpected coverage for $method" }
    }
    return $results.Count
}

try {
    if ($IncludePostgres -and ($env:CSWEET_MEMORY_EVAL_DISPOSABLE -ne '1' -or
        [string]::IsNullOrWhiteSpace($env:CSWEET_MEMORY_EVAL_POSTGRES))) {
        throw 'Explicitly configure a disposable CSWEET_MEMORY_EVAL_POSTGRES and CSWEET_MEMORY_EVAL_DISPOSABLE=1. The fixture creates and drops test databases.'
    }
    New-Item -ItemType Directory -Path $run | Out-Null
    Write-Host "Memory baseline reports in $run"
    $tests = Get-MemoryBaselineAssembly 'tools/CSweet.Memory.Evaluate.Tests'
    $tool = (Resolve-Path "$root/tools/CSweet.Memory.Evaluate/bin/$Configuration/net10.0/CSweet.Memory.Evaluate.dll").Path
    $counts = [ordered]@{ evaluator = Invoke-MemoryBaselineTests $tests 'evaluator' }
    if ($counts.evaluator -lt 31) { throw 'Incomplete evaluator test coverage' }
    $providers = @('sqlite')
    $hashes = [ordered]@{ evaluator = (Get-FileHash $tool).Hash }
    $callback = @()
    $failures = @()
    if ($IncludePostgres) {
        $providers += 'postgres'
        $env:CSWEET_MEMORY_TEST_POSTGRES = $env:CSWEET_MEMORY_EVAL_POSTGRES
        $platform = Get-MemoryBaselineAssembly 'tests/CSweet.UnitTests'
        $hashes.platformTests = (Get-FileHash $platform).Hash
        $platformPath = Split-Path $platform -Parent
        foreach ($file in 'CSweet.Memory', 'CSweet.Memory.PostgreSql','CSweet.Memory.Abstractions') {
            $hashes[$file] = (Get-FileHash "$platformPath/$file.dll").Hash
            if ($hashes[$file] -ne (Get-FileHash "$(Split-Path $tool -Parent)/$file.dll").Hash) {
                throw "Platform and evaluator use different builds of $file"
            }
        }
        foreach ($file in 'CSweet.Agent.SDK','CSweet.Agent.Testing','CSweet.Infrastructure') {
            $hashes[$file] = (Get-FileHash "$platformPath/$file.dll").Hash
        }
        $counts.platform = Invoke-MemoryBaselineTests $platform 'platform' @{
            RecallFiltersIneligibleMemoryAndEscapesRememberedDelimiters = 1
            RelationshipMemory_IsRecalledAcrossConversationsAndBrowsable = 2
            PostgreSqlAlignedNamespacesPreservePrivateHistory = 1
            SqliteAlignedNamespacesPreservePrivateHistory = 1
            PairedCapturePersistsEveryInputAndLinksEveryDerivedKind = 1
            FailedApplyRollsBackAndReplaysAcceptedExtractionWithoutCallingProviderAgain = 1
            RecallReceiptIsRecheckedOnActualProviderHttpRetry = 1
            InstructionProviderInjectsOnlyCurrentPublishedCaseTextAndTracksItsProvenance = 3
            InstructionProviderRejectsOversizedContextWithoutSilentlyDroppingInstructions = 2
        }
        $env:CSWEET_MEMORY_CHALLENGE_RESULTS = $run
        $counts.callback = Invoke-MemoryBaselineTests $platform 'callback' @{
            MemoryBaselineLaunchReachesCallbackWithAndWithoutOptionalRecall = 1
        }
        $callback = Get-Content "$run/launch-callback.json" -Raw | ConvertFrom-Json
        if ($callback.Count -ne 2 -or $callback[0].mode -ne 'off' -or $callback[1].mode -ne 'current') {
            throw 'Incomplete callback measurements'
        }
        if ($callback[1].requiredCopies -ne 1 -or $callback[1].distractorCopies -ne 0) {
            $failures += 'callback/launch-signal'
        }
    }
    $retrieval = foreach ($provider in $providers) {
        dotnet $tool $provider $run $Distractors $Repetitions independent > "$run/$provider.log"
        $code = $LASTEXITCODE
        if ($code -notin 0,1) { throw "$provider evaluator failed with exit $code" }
        $report = Get-Content "$run/retrieval-independent-$provider-$Distractors.json" -Raw | ConvertFrom-Json
        $warm = @($report.summaries | Where-Object {
            $_.phase -eq 'warm' -and $_.metrics.Split -eq 'evaluation' -and $_.metrics.Mode -eq 'current'
        })
        if ($report.provider -ne $provider -or $report.repetitions -ne $Repetitions -or
            $report.distractors -ne $Distractors -or $report.scenarios -ne 27 -or
            @($callback | Where-Object { $_.datasetHash -ne $report.datasetHash }).Count -or
            $warm.Count -ne 1 -or $warm[0].metrics.Samples -ne 20 * $Repetitions -or
            $report.harnessAssemblyHash -ne $hashes.evaluator -or $report.uninstrumentedSamples) {
            throw "Incomplete or mismatched $provider evidence"
        }
        $issues = @($report.qualityFailures | ForEach-Object { "$provider/$($_.Split)/$($_.Gate)" })
        if ($report.failures.Count) { $issues += "$provider/forbidden" }
        if (($issues.Count -gt 0) -ne ($code -eq 1)) { throw "Inconsistent $provider exit status" }
        $failures += $issues
        [ordered]@{ provider = $provider; datasetHash = $report.datasetHash; scenarioHash = $report.scenarioHash
            store = $report.storeAssembly; warm = $warm[0].metrics }
    }
    $summary = [ordered]@{
        schema = 1; configuration = $Configuration; prebuilt = [bool]$NoBuild; hashes = $hashes
        tests = $counts; distractors = $Distractors; repetitions = $Repetitions
        retrieval = @($retrieval); callback = $callback; failures = $failures
        liveJudgment = 'not run'; releaseAcceptance = 'incomplete'
    }
    $summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$run/summary.json" -Encoding utf8
    if ($failures.Count) {
        Write-Host "Failed gates $($failures -join ', ')"
        exit 1
    }
    Write-Host 'Selected baseline gates passed. Release acceptance remains incomplete.'
    exit 0
}
catch {
    [Console]::Error.WriteLine("Incomplete memory baseline. $($_.Exception.Message)")
    exit 2
}
finally {
    $env:CSWEET_MEMORY_TEST_POSTGRES = $previousDatabase
    $env:CSWEET_MEMORY_CHALLENGE_RESULTS = $previousResults
}
