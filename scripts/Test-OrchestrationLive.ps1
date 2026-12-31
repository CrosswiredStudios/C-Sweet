# Run after building the orchestration baseline, QA tests and SDK tests in Release.
# Only use an inference endpoint approved to receive the selected planning snapshot.
[CmdletBinding(DefaultParameterSetName = 'Run')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Run')][uri]$ModelUrl,
    [Parameter(Mandatory, ParameterSetName = 'Run')][string]$Model,
    [Parameter(Mandatory, ParameterSetName = 'Run')][string]$PlanningInput,
    [Parameter(ParameterSetName = 'Run')][string]$RepeatSnapshot,
    [Parameter(ParameterSetName = 'Run')][string]$WorkflowBuild,
    [Parameter(Mandatory, ParameterSetName = 'Reports')][string]$VerifyReports,
    [Parameter(ParameterSetName = 'Reports')][switch]$P1Archive,
    [Parameter(ParameterSetName = 'Reports')][switch]$P2Archive,
    [Parameter(ParameterSetName = 'Reports')][switch]$P3Archive,
    [Parameter(ParameterSetName = 'Reports')][switch]$P6Archive,
    [Parameter(ParameterSetName = 'Reports')][switch]$P7Archive,
    [Parameter(ParameterSetName = 'Reports')][switch]$P8Archive,
    [string]$GameDirectorRepositoryRoot = '',
    [string]$SourceRepositoriesRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent)
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$qa = if ($env:CSweetGameQARepositoryRoot) { $env:CSweetGameQARepositoryRoot } else { Join-Path $SourceRepositoriesRoot 'CSweet.Agent.QA.VideoGame' }
$sdk = Join-Path $SourceRepositoriesRoot 'CSweet.Agent.Sdk'
$checks = [ordered]@{
    'qa' = @{
        project = "$qa/tests/CSweet.Agent.QA.VideoGame.Tests"
        cases = @('BrowserRecoveryTests.Live_independent_audit_checks_all_eight_clean_checkout_obligations',
            'BrowserRecoveryTests.Live_correction_review_distinguishes_renaming_from_a_weaker_check',
            'BrowserRecoveryTests.Live_independent_audit_checks_the_clean_development_launch',
            'VerificationDeliveryTests.Live_QA_selects_the_committed_record_runner')
    }
    'sdk' = @{
        project = "$sdk/tests/CSweet.Agent.SDK.Tests"
        cases = @('DeliveryCorrectionCoordinatorTests.Live_planning_groups_same_failure_and_keeps_distinct_repairs',
            'ProjectStatusInquiryTests.LiveManagerDistinguishesPlanningFromStatusAndReportsTheBlocker',
            'EvidencePolicyTests.Focused_checks_can_use_direct_measurements_but_never_infer_them_from_a_visible_page',
            'EvidencePolicyTests.Live_review_challenges_stitched_steps_and_visible_state_contradictions')
    }
    'workflow' = @{
        project = "$root/tests/CSweet.GameRoleWorkflow.Tests"
        cases = @('FreshTeamSprintJourneyTests.Live_returned_plan_starts_third_sprint_and_leases_only_new_work',
            'FreshTeamSprintJourneyTests.Live_returned_plan_isolates_a_retained_queue_during_pickup',
            'FreshTeamSprintJourneyTests.Live_P7_links_existing_work_without_an_empty_sprint',
            'FreshTeamSprintJourneyTests.Live_P7_plans_independent_document_increments',
            'FreshTeamSprintJourneyTests.Live_P8_QA_checks_the_delivered_rules_before_closure',
            'FreshTeamSprintJourneyTests.Live_P8_QA_returns_the_wrong_score_rule',
            'FreshTeamSprintJourneyTests.Live_P8_independent_peer_checks_the_same_delivery',
            'FreshTeamSprintJourneyTests.Live_P8_QA_checks_deployment_readback',
            'ProjectLifecycleJourneyTests.Live_manager_selects_and_reviews_demo_gates(scenario: "legacy", expected: "Pending")',
            'ProjectLifecycleJourneyTests.Live_manager_selects_and_reviews_demo_gates(scenario: "ticket", expected: "Approved")',
            'ProjectLifecycleJourneyTests.Live_manager_selects_and_reviews_demo_gates(scenario: "missing", expected: "Pending")',
            'FreshTeamSprintJourneyTests.Live_producer_separates_reminders_from_the_release_decision',
            'FreshTeamSprintJourneyTests.Live_director_separates_reminders_from_the_release_decision',
            'FreshTeamSprintJourneyTests.Live_software_report_reaches_independent_QA',
            'FreshTeamSprintJourneyTests.Live_software_report_respects_a_management_hold',
            'FreshTeamSprintJourneyTests.Live_tooling_direction_reaches_the_assigned_independent_reviewer',
            'FreshTeamSprintJourneyTests.Live_second_checkout_stop_requires_ticket_scope_and_one_final_lease',
            'FreshTeamSprintJourneyTests.Live_integration_repair_verifies_both_targets_and_resubmits(substitute: False)',
            'FreshTeamSprintJourneyTests.Live_integration_repair_verifies_both_targets_and_resubmits(substitute: True)')
    }
}

if ($P8Archive -and ($P7Archive -or $P6Archive -or $P1Archive -or $P2Archive -or $P3Archive)) {
    throw 'Select only one historical phase.'
}
if (!($P8Archive -or $P7Archive -or $P6Archive -or $P1Archive -or $P2Archive -or $P3Archive)) {
    $checks.qa.cases += 'BrowserRecoveryTests.Synthetic_missing_image_recovery_uses_the_configured_model'
    $checks.workflow.cases += @(
        'FreshTeamSprintJourneyTests.Live_planner_distinguishes_later_approvals_from_current_evidence',
        'FreshTeamSprintJourneyTests.Live_manager_repairs_misplaced_document_checks',
        'FreshTeamSprintJourneyTests.Live_retained_failed_review_resumes_without_a_manual_retry'
    )
}

function Assert-OrchestrationSnapshot([string]$directory) {
    $manifest = Join-Path $directory 'assemblies.sha256'
    if (!(Test-Path -LiteralPath $manifest -PathType Leaf)) {
        if (@(Get-ChildItem -LiteralPath $directory -Filter 'bin-*' -Directory).Count) {
            throw 'Live assembly snapshot is missing its hash manifest.'
        }
        Write-Host 'No assembly snapshot in this archive. Checking reports only.'
        return
    }
    $expected = @(Get-Content -LiteralPath $manifest)
    $actual = @(foreach ($key in $checks.Keys) {
        $bin = Join-Path $directory "bin-$key"
        $assembly = (Split-Path $checks[$key].project -Leaf) + '.dll'
        if (!(Test-Path -LiteralPath (Join-Path $bin $assembly) -PathType Leaf)) {
            throw "Missing snapshot of $assembly."
        }
        foreach ($file in Get-ChildItem -LiteralPath $bin -Filter 'CSweet*.dll' -File) {
            $hash = (Get-FileHash -LiteralPath $file.FullName).Hash
            "$hash  $key/$($file.Name)"
        }
    })
    if (!$expected.Count -or (Compare-Object -ReferenceObject $expected -DifferenceObject $actual -CaseSensitive)) {
        throw 'Live assembly snapshot differs from the recorded inputs.'
    }
    Write-Host "Verified $($actual.Count) C-Sweet assembly hashes."
}

function Get-FrozenInputs([string]$directory) {
    $files = foreach ($key in $checks.Keys) {
        $bin = (Resolve-Path -LiteralPath (Join-Path $directory "bin-$key")).Path
        foreach ($file in Get-ChildItem -LiteralPath $bin -File -Recurse) {
            $relative = $file.FullName.Substring($bin.Length + 1).Replace('\','/')
            "$((Get-FileHash -LiteralPath $file.FullName).Hash)  $key/$relative"
        }
    }
    $files | Sort-Object -CaseSensitive
}

function Assert-FrozenInputs([string]$directory) {
    $expected = @(Get-Content -LiteralPath (Join-Path $directory 'inputs.sha256'))
    $actual = @(Get-FrozenInputs $directory)
    if (!$expected.Count -or (Compare-Object $expected $actual -CaseSensitive)) {
        throw 'The test binaries, dependencies or fixtures changed.'
    }
    $candidate = Get-Content -LiteralPath (Join-Path $directory 'candidate.json') -Raw | ConvertFrom-Json
    if (!$candidate.model -or $candidate.inputs -ne (Get-FileHash (Join-Path $directory 'inputs.sha256')).Hash) {
        throw 'Candidate metadata does not match the frozen inputs.'
    }
}

function Assert-OrchestrationLiveReport([string]$directory, [string]$key) {
    $suite = $checks[$key]
    $project = Split-Path $suite.project -Leaf
    $report = [xml](Get-Content -LiteralPath (Join-Path $directory "$key.trx") -Raw -Encoding UTF8)
    $summary = $report.TestRun.ResultSummary
    $results = @($report.TestRun.Results.UnitTestResult)
    $count = $suite.cases.Count
    if ($summary.outcome -ne 'Completed' -or $summary.Counters.total -ne $count -or
        $summary.Counters.executed -ne $count -or $summary.Counters.notExecuted -ne '0' -or
        $summary.Counters.failed -ne '0' -or $summary.Counters.passed -ne $count -or $results.Count -ne $count) {
        throw "Expected $count passing $key cases in a completed test run."
    }
    # Each theory row must have its own result and definition. Counting method substrings
    # alone would allow a duplicate of the first implementation to replace the second.
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $executions = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($case in $suite.cases) {
        $name = "$project.$case"
        $matchesForCase = @($results | Where-Object { $_.testName -ceq $name })
        if ($matchesForCase.Count -ne 1 -or $matchesForCase[0].outcome -ne 'Passed') {
            throw "Expected exactly one passing result for $name."
        }
        $result = $matchesForCase[0]
        $definitions = @($report.TestRun.TestDefinitions.UnitTest | Where-Object { $_.id -eq $result.testId })
        if (!$result.testId -or !$seen.Add($result.testId) -or !$result.executionId -or
            !$executions.Add($result.executionId) -or $definitions.Count -ne 1 -or
            $definitions[0].name -cne $name -or $definitions[0].Execution.id -ne $result.executionId -or
            [IO.Path]::GetFileName($definitions[0].TestMethod.codeBase) -ne "$project.dll") {
            throw "Mismatched test identity for $name."
        }
    }
    Write-Host "Verified $count distinct passing cases in $key.trx"
}

function Assert-TargetReport([string]$directory) {
    $report = Get-Content (Join-Path $directory 'deployment.json') -Raw | ConvertFrom-Json
    $seen = $report.observations
    if ($report.target -cnotmatch '^csweet-t14-[a-f0-9]{12}$' -or
        $report.unacknowledgedProvider -cne $report.receipts[1].provider -or
        $report.receipts.Count -ne 5 -or @($report.receipts.route | Sort-Object -Unique).Count -ne 1 -or
        @($report.receipts.image | Sort-Object -Unique).Count -ne 3 -or
        ($report.receipts.mode -join ',') -cne 'normal,normal,bypass,normal,normal') {
        throw 'The deployment report does not identify the isolated target and release sequence.'
    }
    foreach ($item in $report.receipts) {
        if ($item.route -notmatch '^127\.0\.0\.1:[0-9]+$' -or $item.image -cnotmatch '^sha256:[a-f0-9]{64}$' -or
            $item.provider -cnotmatch '^[a-f0-9]{64}$' -or $item.source -cnotmatch '^[a-f0-9]{64}$' -or
            $item.commit -cnotmatch '^(?:[a-f0-9]{40}|[a-f0-9]{64})$') { throw 'Missing deployment identity.' }
    }
    $observed = @{ old = 0; initial = 1; restart = 1; misconfigured = 2; rollback = 3; recovered = 4 }
    foreach ($name in $observed.Keys) {
        $sample = $seen.$name
        $expected = if ($name -in 'old','initial','restart','misconfigured') { 1 } else { $observed[$name] }
        $correct = $name -in 'initial','restart','recovered'
        $rows = if ($correct) { 'start,inside,end' } else { 'before,start,inside,end,after' }
        if ($sample.ready -ne $true -or $sample.denied -ne 403 -or $sample.priorCount -ne 5 -or
            $sample.image -cne $report.receipts[$observed[$name]].image -or
            $sample.expected -cne $report.receipts[$expected].image -or
            ($sample.rows -join ',') -cne $rows -or $sample.passed -ne $correct) {
            throw "Deployment readback failed for $name."
        }
    }
    if (!$report.cleanup -or !$seen.initial.passed -or !$seen.restart.passed -or !$seen.recovered.passed -or
        $seen.old.passed -ne $false -or $seen.misconfigured.passed -ne $false -or
        $seen.old.image -eq $seen.old.expected -or $seen.rollback.image -ne $seen.old.image -or
        $seen.misconfigured.image -ne $seen.initial.image -or $seen.recovered.image -eq $seen.initial.image -or
        @($report.receipts.provider | Sort-Object -Unique).Count -ne 5 -or
        ($report.receipts.operation -join ',') -ne 'control,promotion,misconfigured,rollback,recovery') {
        throw 'Incomplete deployment, recovery or cleanup evidence.'
    }
}

if ($PSCmdlet.ParameterSetName -eq 'Reports') {
    if ($P7Archive -and ($P6Archive -or $P1Archive -or $P2Archive -or $P3Archive)) { throw 'Select one archive.' }
    if ($P7Archive -or $P6Archive -or $P1Archive -or $P2Archive -or $P3Archive) {
        $checks.workflow.cases = @($checks.workflow.cases | Where-Object { $_ -notlike '*Live_P8_*' -and $_ -notlike 'ProjectLifecycleJourneyTests.*' })
    } else { Assert-TargetReport $VerifyReports }
    if ($P6Archive -and ($P1Archive -or $P2Archive -or $P3Archive)) { throw 'Select only one historical phase.' }
    if ($P6Archive -or $P1Archive -or $P2Archive -or $P3Archive) {
        $checks.workflow.cases = @($checks.workflow.cases | Where-Object { $_ -notlike '*Live_P7_*' })
    }
    if (($P1Archive -and $P2Archive) -or ($P3Archive -and ($P1Archive -or $P2Archive))) { throw 'Select only one historical phase.' }
    if ($P1Archive -or $P2Archive -or $P3Archive) {
        $checks.workflow.cases = @($checks.workflow.cases | Where-Object {
            $_ -ne 'FreshTeamSprintJourneyTests.Live_second_checkout_stop_requires_ticket_scope_and_one_final_lease'
        })
    }
    if ($P1Archive -or $P2Archive) {
        $checks.workflow.cases = @($checks.workflow.cases | Where-Object { $_ -notlike '*_separates_reminders_from_the_release_decision' })
    }
    if ($P1Archive) {
        $checks.workflow.cases = @($checks.workflow.cases | Where-Object {
            $_ -ne 'FreshTeamSprintJourneyTests.Live_returned_plan_isolates_a_retained_queue_during_pickup'
        })
    }
    if (!($P8Archive -or $P7Archive -or $P6Archive -or $P1Archive -or $P2Archive -or $P3Archive)) {
        Assert-FrozenInputs $VerifyReports
    }
    Assert-OrchestrationSnapshot $VerifyReports
    foreach ($key in $checks.Keys) { Assert-OrchestrationLiveReport $VerifyReports $key }
    Write-Host 'Saved report coverage verified. No agents or models were run.'
    return
}

$run = Join-Path $root ('artifacts/orchestration/live-' + [Guid]::NewGuid().ToString('N'))
$planning = (Resolve-Path -LiteralPath $PlanningInput).Path
$endpoint = $ModelUrl.AbsoluteUri.TrimEnd('/')
if ($ModelUrl.Scheme -notin 'http','https' -or $ModelUrl.UserInfo -or $ModelUrl.Query -or $ModelUrl.Fragment) {
    throw 'Use an approved HTTP model base URL without inline credentials or parameters.'
}
$versions = [xml](Get-Content (Join-Path $root 'Directory.Packages.props') -Raw)
$agents = [ordered]@{
    'CSweet.Agent.QA.VideoGame' = 'CSweet.Agent.QA.VideoGame'
    'CSweet.Agent.Producer.VideoGame' = 'CSweet.Agent.Producer.VideoGame'
    'CSweet.Agent.Director.VideoGame' = 'CSweet.Agent.Director.VideoGame'
    'CSweet.Agents.ChiefOfStaff' = 'CSweet.Agent.ChiefOfStaff'
    'CSweet.Agent.TechnicalDirector.VideoGame' = 'CSweet.Agent.TechnicalDirector.VideoGame'
    'CSweet.Agent.Engineer.VideoGame' = 'CSweet.Agent.Engineer.VideoGame'
    'CSweet.Agents.SoftwareDeveloper' = 'CSweet.Agent.SoftwareDeveloper'
}
if ($RepeatSnapshot) {
    if ($WorkflowBuild) { throw 'Choose the frozen run or a new workflow build.' }
    Assert-OrchestrationSnapshot $RepeatSnapshot
    Assert-FrozenInputs $RepeatSnapshot
}
New-Item -ItemType Directory -Path $run | Out-Null
foreach ($key in $checks.Keys) {
    $suite = $checks[$key]
    # Test hosts keep DLLs open on Windows. Freeze the test inputs once, before
    # any inference, so rebuilding a producer or another suite cannot replace them.
    $source = if ($RepeatSnapshot) { Join-Path $RepeatSnapshot "bin-$key" }
              elseif ($WorkflowBuild -and $key -eq 'workflow') { (Resolve-Path -LiteralPath $WorkflowBuild).Path }
              else { Join-Path $suite.project 'bin/Release/net10.0' }
    $bin = Join-Path $run "bin-$key"
    Copy-Item -LiteralPath $source -Destination $bin -Recurse
    foreach ($file in Get-ChildItem -LiteralPath $bin -Filter 'CSweet*.dll') {
        $hash = (Get-FileHash -LiteralPath $file.FullName).Hash
        if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $source $file.Name)).Hash) {
            throw "Build changed during snapshot of $($file.Name)."
        }
        "$hash  $key/$($file.Name)" | Add-Content -LiteralPath (Join-Path $run 'assemblies.sha256')
    }
    $suite.assembly = (Resolve-Path (Join-Path $bin ((Split-Path $suite.project -Leaf) + '.dll'))).Path
    $dependencies = @('CSweet.Agent.SDK','CSweet.Agent.Testing','CSweet.WorkManagement.Contracts')
    if ($suite -eq $checks.qa) { $dependencies += 'CSweet.Agent.QA.VideoGame' }
    if ($suite -eq $checks.workflow) { $dependencies += $agents.Keys }
    foreach ($package in $dependencies) {
        $expected = if ($agents.Contains($package)) {
            $manifest = if ($package -eq 'CSweet.Agent.Director.VideoGame' -and $GameDirectorRepositoryRoot) {
                Join-Path $GameDirectorRepositoryRoot 'csweet-plugin.json'
            } elseif ($package -eq 'CSweet.Agent.QA.VideoGame') {
                Join-Path $qa 'csweet-plugin.json'
            } elseif ($package -eq 'CSweet.Agent.Producer.VideoGame' -and $env:CSweetGameProducerRepositoryRoot) {
                Join-Path $env:CSweetGameProducerRepositoryRoot 'csweet-plugin.json'
            } elseif ($package -eq 'CSweet.Agent.TechnicalDirector.VideoGame' -and $env:CSweetGameTechnicalDirectorRepositoryRoot) {
                Join-Path $env:CSweetGameTechnicalDirectorRepositoryRoot 'csweet-plugin.json'
            } else {
                Join-Path $SourceRepositoriesRoot "$($agents[$package])/csweet-plugin.json"
            }
            (Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json).version
        } else {
            ($versions.Project.ItemGroup.PackageVersion | Where-Object Include -eq $package).Version
        }
        $file = (Resolve-Path (Join-Path $bin "$package.dll")).Path
        $actual = [Reflection.AssemblyName]::GetAssemblyName($file).Version.ToString(3)
        if (!$expected -or $expected -ne $actual) { throw "$file loaded $actual. Rebuild for $expected." }
    }
}
Get-FrozenInputs $run | Set-Content -LiteralPath (Join-Path $run 'inputs.sha256') -Encoding utf8
# Retain hashes only. The approved input directory stays outside the report.
$planningHashes = [ordered]@{}
foreach ($name in 'sources','history','findings','feedback','proposal','request') {
    $planningHashes[$name] = (Get-FileHash -LiteralPath (Join-Path $planning "$name.json")).Hash
}
$candidate = [ordered]@{
    model = $Model
    inputs = (Get-FileHash -LiteralPath (Join-Path $run 'inputs.sha256')).Hash
    planning = $planningHashes
    runner = (Get-FileHash -LiteralPath $PSCommandPath).Hash
    target = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'test-delivery-target.py')).Hash
    outputTokens = 8192
}
$candidate | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $run 'candidate.json') -Encoding utf8
if ($RepeatSnapshot -and (Get-FileHash (Join-Path $RepeatSnapshot 'candidate.json')).Hash -ne
    (Get-FileHash (Join-Path $run 'candidate.json')).Hash) {
    throw 'The candidate changed. Register a new comparison before starting inference.'
}
$available = Invoke-RestMethod "$endpoint/models" -MaximumRedirection 0 -TimeoutSec 15
if ($available.data.id -cnotcontains $Model) { throw 'The requested model is unavailable.' }
Write-Host "Recording $Model results in $run"
$deployment = Join-Path $run 'deployment.json'
& python -B (Join-Path $PSScriptRoot 'test-delivery-target.py') $deployment
if ($LASTEXITCODE) { throw "Deployment exercise failed. Inspect $deployment before proceeding." }
Assert-TargetReport $run
$failures = @()
foreach ($key in $checks.Keys) {
    $suite = $checks[$key]
    $envArgs = @()
    $prefixes = switch ($key) {
        'qa' { 'CSWEET_QA_IMAGE_LIVE','CSWEET_RECORD' }
        'sdk' { 'CSWEET_REVIEW' }
        'workflow' { 'CSWEET_CORRECTION','CSWEET_NEON_CHECKPOINT','CSWEET_RECOVERY','CSWEET_GATE' }
    }
    foreach ($prefix in $prefixes) {
        $urlKey = if ($key -eq 'sdk') { 'CSWEET_REVIEW_MODEL_URL' } else { "${prefix}_URL" }
        $envArgs += @('--environment', "$urlKey=$endpoint", '--environment', "${prefix}_MODEL=$Model")
    }
    if ($key -eq 'workflow') {
        $envArgs += @('--environment', "CSWEET_DEPLOYMENT_REPORT=$deployment", '--environment', "CSWEET_REVIEW_INPUT=$planning", '--environment', 'CSWEET_NEON_CHECKPOINT_MODE=live',
            '--environment', 'CSWEET_NEON_CHECKPOINT_OUTPUT_TOKENS=8192', '--environment', 'CSWEET_GATE_OUTPUT_TOKENS=8192')
    }
    $methods = $suite.cases | ForEach-Object { $_.Split('(')[0] } | Sort-Object -Unique
    $filter = ($methods | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
    if ($key -ne 'sdk') { $filter = "Category=AgentHarness&($filter)" }
    & dotnet test $suite.assembly @envArgs --filter $filter --results-directory $run --logger "trx;LogFileName=$key.trx"
    if ($LASTEXITCODE -ne 0) { $failures += $key; continue }
    try { Assert-OrchestrationLiveReport $run $key }
    catch { Write-Warning $_.Exception.Message; $failures += $key }
}
if ($failures.Count) { throw "Live verification incomplete in $run. Check $($failures -join ', ')." }
Assert-OrchestrationSnapshot $run
Assert-FrozenInputs $run
foreach ($name in $planningHashes.Keys) {
    if ($planningHashes[$name] -ne (Get-FileHash -LiteralPath (Join-Path $planning "$name.json")).Hash) {
        throw 'Planning evidence changed during the test.'
    }
}
$total = ($checks.Values | ForEach-Object { $_.cases.Count } | Measure-Object -Sum).Sum
Write-Host "All $total live checks passed."
