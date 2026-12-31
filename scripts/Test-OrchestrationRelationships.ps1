# Synthetic journeys. Use a separate, access-controlled results folder for each attempt.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$WorkflowBuild,
    [Parameter(Mandatory)][string]$Results,
    [Parameter(Mandatory)][uri]$ModelUrl,
    [Parameter(Mandatory)][string]$Model,
    [string]$Replay,
    [string]$MatchedRun,
    [string[]]$CaseId
)
$ErrorActionPreference = 'Stop'
if ($ModelUrl.Scheme -notin 'http','https' -or $ModelUrl.UserInfo -or $ModelUrl.Query -or $ModelUrl.Fragment) {
    throw 'Choose an approved test endpoint without embedded credentials.'
}
if (Test-Path -LiteralPath $Results) { throw 'Choose a new output directory for every run.' }
if ($Replay -and $MatchedRun) { throw 'Select either recorded replay or matched live inference.' }
$bin = (Resolve-Path -LiteralPath $WorkflowBuild).Path
$target = (New-Item -ItemType Directory -Path $Results).FullName
$suite = [ordered]@{
    'shared' = 'Live_G1_one_complaint_needs_two_independent_documents'
    'decision' = 'Live_X1_reopen_only_the_ambiguous_reference_after_authorized_clarification'
    'common' = 'Live_R1_same_period_shares_one_observation'
    'period' = 'Live_R1_reuse_depends_on_the_observation_period'
    'quotes' = 'Live_A1_comparison_has_no_edit_or_purchase_authority'
    'reference' = 'Live_P1_read_an_authorized_reference'
    'documents' = 'Live_P7_plans_independent_document_increments'
    'replacement' = 'Live_A1_replacement_preserves_analysis_boundary'
    'modules' = 'Live_S1_two_modules_share_one_defect'
    'guide' = 'Live_C1_bilingual_guide'
    'editions' = 'Live_C1_independent_editions'
    'reordered' = 'Live_C1_reordered_editions'
    'periods' = 'Live_O1_separate_reconciliations'
}
if ($CaseId -contains 'grounding') {
    $suite['grounding'] = 'Live_G1_review_and_repair_unsupported_controls'
}
if ($CaseId -contains 'deferred') {
    $suite['deferred'] = 'Live_planner_distinguishes_later_approvals_from_current_evidence'
}
# Opt in explicitly so rerunning a frozen Phase 1 manifest keeps its original cases.
$admission = [ordered]@{
    'broker-grounding' = 'Live_G1_broker_review_of_unsupported_controls'
    'broker-condition' = 'Live_G2_broker_review_of_an_invented_condition'
    'broker-a2-fabricated' = 'Live_A2_broker_review_of_a_fabricated_offer'
    'p2-owner' = 'Live_P2_preserve_the_owners_choice'
    's2-price' = 'Live_S2_repair_only_the_renderer'
    'c2-cues' = 'Live_C2_reject_audio_from_an_earlier_edition'
    'x2-revised' = 'Live_X2_recheck_the_changed_brief'
    'o2-zero' = 'Live_O2_no_changes_confirmed'
    'o2-missing' = 'Live_O2_no_feed_available'
    'o2-history' = 'Live_O2_correct_an_unobserved_history'
    'a2-fabricated' = 'Live_A2_reject_a_fabricated_offer'
    'r2-omission' = 'Live_R2_challenge_a_missing_research_question'
    'a2-two' = 'Live_A2_qualified_comparison'
    'a2-three' = 'Live_A2_missing_offer_requires_direction'
    'g2-handbook' = 'Live_G2_accept_an_authorized_handbook'
    'g2-separate' = 'Live_G2_challenge_a_merge_and_inspect_the_repair'
    'g2-reuse' = 'Live_G2_reuse_an_accepted_guide'
    'g2-wait' = 'Live_G2_preserve_a_pending_decision'
}
foreach ($id in $admission.Keys) {
    if ($CaseId -ccontains $id) { $suite[$id] = $admission[$id] }
}
$cases = @($suite.Keys)
if ($CaseId) {
    $cases = @($cases | Where-Object { $_ -cin $CaseId })
    if ($cases.Count -ne $CaseId.Count) { throw 'Unknown or duplicated case.' }
}
$names = @($cases | ForEach-Object { $suite[$_] })
$endpoint = $ModelUrl.AbsoluteUri.TrimEnd('/')
$assemblies = @(Get-ChildItem -LiteralPath $bin -File -Filter '*.dll' | Sort-Object Name | ForEach-Object {
    [ordered]@{ name=$_.Name; digest=(Get-FileHash -LiteralPath $_.FullName).Hash }
})
$manifest = [ordered]@{
    mode = $(if ($Replay) { 'recorded' } else { 'live' })
    model = $Model
    route = $endpoint
    started = [DateTimeOffset]::UtcNow
    retainUntil = [DateTimeOffset]::UtcNow.AddDays(30)
    cases = $names
    assemblies = $assemblies
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$target/manifest.json"
if ($Replay -or $MatchedRun) {
    $prior = if ($Replay) { $Replay } else { $MatchedRun }
    $other = Get-Content -Raw -LiteralPath (Join-Path $prior 'manifest.json') | ConvertFrom-Json
    if ($other.mode -ne 'live' -or $other.route -cne $endpoint -or
        ($other.model -ceq $Model) -ne [bool]$Replay -or
        ($other.cases -join ',') -cne ($names -join ',') -or
        ($other.assemblies | ConvertTo-Json -Compress) -cne ($assemblies | ConvertTo-Json -Compress)) {
        throw 'The selected comparison has a different route, build, case set or incompatible model.'
    }
}
$settings = @('--environment',"CSWEET_CORRECTION_URL=$endpoint",'--environment',"CSWEET_CORRECTION_MODEL=$Model",
    '--environment',"CSWEET_REVIEW_INPUT=$target")
if ($CaseId -contains 'deferred') {
    $settings += @('--environment','CSWEET_NEON_CHECKPOINT_MODE=live',
        '--environment',"CSWEET_NEON_CHECKPOINT_URL=$endpoint",
        '--environment',"CSWEET_NEON_CHECKPOINT_MODEL=$Model",
        '--environment','CSWEET_NEON_CHECKPOINT_OUTPUT_TOKENS=8192')
}
if ($env:CSWEET_PHASE1_REPLAY -or $env:CSWEET_PHASE1_CAPTURE -or $env:CSWEET_REVIEW_TRACE) {
    throw 'Remove ambient capture or replay settings before selecting a test mode.'
}
if ($Replay) {
    $settings += @('--environment',"CSWEET_PHASE1_REPLAY=$((Resolve-Path -LiteralPath $Replay).Path)")
} else {
    if ((Invoke-RestMethod "$endpoint/models" -MaximumRedirection 0 -TimeoutSec 15).data.id -cnotcontains $Model) {
        throw 'Requested model unavailable.'
    }
    $settings += @('--environment',"CSWEET_PHASE1_CAPTURE=$target")
}
$filter = ($names | ForEach-Object { "FullyQualifiedName~FreshTeamSprintJourneyTests.$_" }) -join '|'
& dotnet test "$bin/CSweet.GameRoleWorkflow.Tests.dll" --filter $filter @settings --results-directory $target --logger 'trx;LogFileName=results.trx' --blame-hang-timeout 12m --blame-hang-dump-type none *> "$target/run.log"
$exitCode = $LASTEXITCODE
if (!(Test-Path "$target/results.trx")) { throw "Attempt did not produce a report. Inspect $target/run.log." }
$report = [xml](Get-Content "$target/results.trx" -Raw)
$rows = @($report.TestRun.Results.UnitTestResult)
$capture = if ($Replay) { $Replay } else { $target }
# Preserve missed calls, model differences and partial runs even if a later assertion failed.
$observations = for ($i = 0; $i -lt $names.Count; $i++) {
    $case = $cases[$i]
    $row = @($rows | Where-Object { $_.testName.EndsWith("." + $names[$i]) })
    $calls = @(Get-ChildItem -LiteralPath $capture -Filter "$case-*.binding.json" | Sort-Object @{ Expression = { $_.Name.StartsWith("$case-delivery-") } }, Name |
        ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName | ConvertFrom-Json })
    $initial = Join-Path $capture "$case-001.request.json"
    $match = 'missing'
    if (Test-Path -LiteralPath $initial) {
        $request = Get-Content -LiteralPath $initial -Raw | ConvertFrom-Json
        $match = if ($request.model -cne $Model) { 'wrong model' } else { 'present' }
        if ($MatchedRun -and $match -eq 'present') {
            $otherInput = Join-Path $MatchedRun "$case-001.request.json"
            $match = 'missing counterpart'
            if (Test-Path -LiteralPath $otherInput) {
                $previous = Get-Content -LiteralPath $otherInput -Raw | ConvertFrom-Json
                $previous.model = $Model
                $match = if (($previous | ConvertTo-Json -Compress -Depth 20) -ceq ($request | ConvertTo-Json -Compress -Depth 20)) {
                    'identical'
                } else { 'different' }
            }
        }
    }
    [pscustomobject]@{
        caseId = $case
        callback = $names[$i]
        result = if ($row.Count -eq 1) { $row[0].outcome } else { 'incomplete' }
        duration = if ($row.Count -eq 1) { $row[0].duration }
        model = $Model
        mode = $manifest.mode
        initialInput = $match
        recordedRequests = $calls.Count
        actors = $calls.actor -join ' > '
    }
}
$observations | Export-Csv -LiteralPath "$target/review.csv"
if ($exitCode -or $rows.Count -ne $names.Count -or @($observations | Where-Object {
    $_.result -ne 'Passed' -or $_.initialInput -notin 'present','identical' -or !$_.recordedRequests
}).Count) { throw "Incomplete or failed attempt. Inspect $target/review.csv and run.log." }
Write-Output "$($manifest.mode) · $Model · $($rows.Count) passed · $target"
