# Use a Release build made with sibling SDK and Work Management references disabled.
[CmdletBinding(DefaultParameterSetName='Run')]
param(
    [Parameter(Mandatory)][string]$WorkflowBuild,
    [Parameter(Mandatory)][string]$Packages,
    [Parameter(Mandatory)][string]$Results,
    [Parameter(ParameterSetName='Run')][switch]$StagePackages,
    [Parameter(Mandatory,ParameterSetName='Verify')][switch]$Verify,
    [Parameter(Mandatory,ParameterSetName='Run')][uri]$ModelUrl,
    [Parameter(Mandatory,ParameterSetName='Run')][string]$Model,
    [Parameter(Mandatory,ParameterSetName='Run')][string]$PlanningInput
)
$ErrorActionPreference = 'Stop'
$offline = @{
    'Related_planning_questions_remain_owned_without_blocking_the_first_ticket' = 1
    'Unassigned_planning_check_survives_restart_without_commissioning_unrelated_work' = 1
    'Adrian_startup_PR_is_reviewed_against_its_six_published_criteria' = 10
    'Blocked_proof_or_legacy_pipeline_returns_to_the_same_worker_once_after_executor_update' = 2
    'Directed_mixed_review_reaches_done_once_after_restart' = 4
    'Malformed_review_proof_resumes_the_assigned_developer_once_from_checkpoint' = 2
    'Orchestrated_completion_exposes_the_final_ticket_in_the_producers_sprint_report_after_restart' = 1
    'Repeated_unnamed_timeout_gets_one_manager_diagnosis_on_original_assignment' = 1
    'Retained_validation_failure_returns_to_the_assigned_worker_once_after_restart' = 8
    'Review_response_recovery_preserves_the_checked_publication_and_retry_limit' = 4
    'Stopped_document_returns_linked_checks_and_leases_one_review_after_restart' = 2
    'Work_input_human_reply_requires_the_original_question' = 1
}
$live = @(
    'FreshTeamSprintJourneyTests.Live_returned_plan_starts_third_sprint_and_leases_only_new_work',
    'FreshTeamSprintJourneyTests.Live_returned_plan_isolates_a_retained_queue_during_pickup',
    'FreshTeamSprintJourneyTests.Live_planner_distinguishes_later_approvals_from_current_evidence',
    'FreshTeamSprintJourneyTests.Live_manager_repairs_misplaced_document_checks',
    'FreshTeamSprintJourneyTests.Live_retained_failed_review_resumes_without_a_manual_retry'
)
if ($StagePackages) {
    # Provision a throwaway test host. Leave all builds and installed payloads intact.
    $output = Join-Path $Results 'bin'
    if (Test-Path $output) { throw 'Choose a new package stage.' }
    New-Item -ItemType Directory -Path $Results -Force | Out-Null
    Copy-Item -LiteralPath $WorkflowBuild -Destination $output -Recurse
    $WorkflowBuild = $output
}
$assembly = (Resolve-Path (Join-Path $WorkflowBuild 'CSweet.GameRoleWorkflow.Tests.dll')).Path
foreach ($name in 'CSweet.Agent.SDK','CSweet.Agent.Testing','CSweet.Agent.Producer.VideoGame',
                   'CSweet.Agent.TechnicalDirector.VideoGame','CSweet.Agent.QA.VideoGame') {
    $file = Join-Path $WorkflowBuild "$name.dll"
    $version = [Reflection.AssemblyName]::GetAssemblyName((Resolve-Path $file).Path).Version.ToString(3)
    $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path (Join-Path $Packages "$name.$version.nupkg")).Path)
    try {
        $entry = $archive.GetEntry("lib/net10.0/$name.dll")
        if ($StagePackages) { [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$file,$true) }
        $stream = $entry.Open()
        try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
        if ($hash -ne (Get-FileHash -LiteralPath $file).Hash) { throw "Different package bytes for $name." }
    } finally { $archive.Dispose() }
}
if (!$Verify) {
    if ($ModelUrl.Scheme -notin 'http','https' -or $ModelUrl.UserInfo -or $ModelUrl.Query -or $ModelUrl.Fragment) {
        throw 'Use an approved model endpoint without inline credentials or parameters.'
    }
    $endpoint = $ModelUrl.AbsoluteUri.TrimEnd('/')
    if ((Invoke-RestMethod "$endpoint/models" -MaximumRedirection 0 -TimeoutSec 15).data.id -cnotcontains $Model) {
        throw 'Requested model unavailable.'
    }
    $planning = (Resolve-Path -LiteralPath $PlanningInput).Path
    $settings = @('--environment',"CSWEET_REVIEW_INPUT=$planning",'--environment','CSWEET_NEON_CHECKPOINT_MODE=live',
        '--environment','CSWEET_NEON_CHECKPOINT_OUTPUT_TOKENS=8192','--environment','CSWEET_GATE_OUTPUT_TOKENS=8192')
    foreach ($prefix in 'CSWEET_CORRECTION','CSWEET_NEON_CHECKPOINT','CSWEET_RECOVERY','CSWEET_GATE') {
        $settings += @('--environment',($prefix + '_MODEL=' + $Model),'--environment',($prefix + '_URL=' + $endpoint))
    }
}
foreach ($suite in 'package','package-live') {
    $report = Join-Path $Results "$suite.trx"
    $expected = if ($suite -eq 'package') { $offline } else {
        $rows = @{}
        foreach ($case in $live) { $rows[$case.Split('.')[-1]] = 1 }
        $rows
    }
    if (!$Verify) {
        if (Test-Path -LiteralPath $report) { throw 'Choose a new report directory.' }
        $parameters = @()
        if ($suite -eq 'package-live') { $parameters = $settings }
        $methods = ($expected.Keys | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
        & dotnet test $assembly @parameters --filter "Category=AgentHarness&($methods)" --results-directory $Results --logger "trx;LogFileName=$suite.trx"
        if ($LASTEXITCODE) { throw "$suite failed." }
    }
    [xml]$trx = Get-Content -LiteralPath $report -Raw
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if ($trx.TestRun.ResultSummary.outcome -ne 'Completed') { throw "Incomplete $suite execution." }
    foreach ($case in $trx.TestRun.Results.UnitTestResult) {
        $method = $case.testName.Split('(')[0].Split('.')[-1]
        if ($case.outcome -ne 'Passed' -or !$seen.Add($case.testName) -or !$expected.ContainsKey($method)) {
            throw "Unexpected $suite result for $method."
        }
        $expected[$method]--
    }
    if (@($expected.Values | Where-Object { $_ -ne 0 }).Count) { throw "Missing or extra cases in $suite." }
    Write-Host "$suite verified $($seen.Count) package consumer cases."
}
