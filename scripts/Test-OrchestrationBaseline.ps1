[CmdletBinding()]
param(
    [string]$SourceRepositoriesRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$GameDirectorRepositoryRoot = '',
    [string]$RestoreSource = '',
    [string]$RestoreConfigFile = '',
    [switch]$IncludePostgres
)

$ErrorActionPreference = 'Stop'
if ($IncludePostgres -and !$env:CSWEET_P2_DATABASE) {
    throw 'Set CSWEET_P2_DATABASE for a local disposable PostgreSQL server before running the P2 gate.'
}
$root = Split-Path $PSScriptRoot -Parent
if (!$GameDirectorRepositoryRoot) {
    $GameDirectorRepositoryRoot = Join-Path $SourceRepositoriesRoot 'CSweet.Agent.Director.VideoGame'
}
$sdk = Join-Path $SourceRepositoriesRoot 'CSweet.Agent.Sdk'
$contracts = Join-Path $SourceRepositoriesRoot 'CSweet.WorkManagement.Contracts'
foreach ($path in @($GameDirectorRepositoryRoot, $sdk, $contracts)) {
    if (!(Test-Path -LiteralPath $path -PathType Container)) { throw "Missing checkout $path" }
}
$run = Join-Path $root ('artifacts/orchestration/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
Write-Host "Recording isolated test results in $run"
$common = @('-c', 'Release', '-m:1', '--disable-build-servers', '-p:UseSharedCompilation=false',
    '--results-directory', $run)
if ($RestoreSource) { $common += "-p:RestoreSources=$RestoreSource" }
if ($RestoreConfigFile) { $common += "-p:RestoreConfigFile=$((Resolve-Path -LiteralPath $RestoreConfigFile).Path)" }

# Record declarations separately from runtime grants. No business database or agent payload is read.
$agents = @($GameDirectorRepositoryRoot)
foreach ($name in @('GameDesigner','ChiefOfStaff','UiUxAccessibilityDesigner.VideoGame','Engineer.VideoGame',
    'SoftwareDeveloper','QA.VideoGame','Producer.VideoGame','TechnicalDirector.VideoGame','CreativeDirector.VideoGame')) {
    if ($name -eq 'TechnicalDirector.VideoGame' -and $env:CSweetGameTechnicalDirectorRepositoryRoot) {
        $agents += $env:CSweetGameTechnicalDirectorRepositoryRoot
    } else {
        $agents += Join-Path $SourceRepositoriesRoot "CSweet.Agent.$name"
    }
}
$inventory = foreach ($agent in $agents) {
    $manifest = Join-Path $agent 'csweet-plugin.json'
    $plugin = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
    [pscustomobject]@{
        id = $plugin.id
        version = $plugin.version
        digest = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash
        offers = @($plugin.provides.name | Sort-Object -Unique)
        requests = @($plugin.requires.name | Sort-Object -Unique)
    }
}
$inventory | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $run 'agent-contracts.json') -Encoding UTF8

function Assert-OrchestrationReport([string]$project, [hashtable]$expected) {
    [xml]$report = Get-Content -LiteralPath (Join-Path $run "$project.trx") -Raw -Encoding UTF8
    $cases = @($report.TestRun.Results.UnitTestResult)
    if ($report.TestRun.ResultSummary.outcome -ne 'Completed' -or !$cases.Count -or
        @($cases | Where-Object { $_.outcome -ne 'Passed' }).Count) {
        throw "Missing, skipped or unsuccessful tests in $project"
    }
    foreach ($key in $expected.Keys) {
        $count = @($cases | Where-Object { $_.testName.Contains($key) }).Count
        if ($count -lt $expected[$key]) { throw "Expected at least $($expected[$key]) $key cases, found $count" }
    }
    Write-Host "$project verified $($cases.Count) cases"
}

$versions = [xml](Get-Content (Join-Path $root 'Directory.Packages.props') -Raw)
function Assert-WorkPackages([string]$directory) {
    foreach ($name in 'CSweet.Agent.SDK','CSweet.Agent.Testing','CSweet.WorkManagement.Contracts') {
        $expected = ($versions.Project.ItemGroup.PackageVersion | Where-Object Include -eq $name).Version
        $actual = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $directory "$name.dll")).Version.ToString(3)
        if ($actual -ne $expected) { throw "$name expected $expected, found $actual at $directory" }
    }
}

function Invoke-OrchestrationSuite([string]$project, [string]$filter, [hashtable]$expected) {
    $suite = Join-Path $root "tests/$project"
    & dotnet test $suite @common --filter $filter --logger "trx;LogFileName=$project.trx"
    if ($LASTEXITCODE -ne 0) { throw "$project failed. Inspect $run before proceeding." }
    Assert-WorkPackages (Join-Path $suite 'bin/Release/net10.0')
    Assert-OrchestrationReport $project $expected
}

$hive = Join-Path $run 'template-hive'
$project = Join-Path $run 'BrickObserver'
& dotnet new install (Join-Path $sdk 'templates/CSweet.Agent.Template') --debug:custom-hive $hive
if ($LASTEXITCODE) { throw 'SDK template installation failed.' }
& dotnet new csweet-agent --debug:custom-hive $hive --name BrickObserver --output $project --AgentId com.example.brick-observer --DisplayName 'Brick observer' --PublisherId com.example --PublisherName Example --PrimaryCapability sample.observation.v1
if ($LASTEXITCODE) { throw 'SDK starter generation failed.' }
& dotnet test $project @common '-p:ManagePackageVersionsCentrally=false' --logger 'trx;LogFileName=starter.trx'
if ($LASTEXITCODE) { throw 'SDK starter tests failed.' }
Assert-WorkPackages (Join-Path $project 'tests/BrickObserver.Tests/bin/Release/net10.0')
Assert-OrchestrationReport 'starter' @{ 'BrickObserver.Tests' = 9; 'UnsupportedCapability_FailsSafely' = 1; 'PrimaryCapability_ReturnsTypedResultAndProgress' = 1
    'Unfamiliar_requester_gets_one_correlated_clarification_after_restart' = 1; 'Advertised_primary_handler_produces_the_declared_shape' = 1 }

$previousSpecialist = $env:CSWEET_TEST_SPECIALIST
$previousManifest = $env:CSWEET_TEST_MANIFEST
try {
    $env:CSWEET_TEST_SPECIALIST = Join-Path $project 'src/BrickObserver/bin/Release/net10.0/BrickObserver.dll'
    $env:CSWEET_TEST_MANIFEST = Join-Path $project 'csweet-plugin.json'
    $requester = Join-Path $sdk 'samples/FirstContact'
    & dotnet test $requester @common '-p:UseLocalCSweetWorkManagementContracts=false' --logger 'trx;LogFileName=first-contact.trx'
    if ($LASTEXITCODE) { throw 'First contact using the independently built requester failed.' }
    Assert-WorkPackages (Join-Path $requester 'bin/Release/net10.0')
    Assert-OrchestrationReport 'first-contact' @{ 'Independent_requester_discovers_only_authorized_offers' = 3 }
} finally {
    $env:CSWEET_TEST_SPECIALIST = $previousSpecialist
    $env:CSWEET_TEST_MANIFEST = $previousManifest
}

$common += @('-p:UseLocalCSweetAgentSdk=true', "-p:CSweetAgentSdkRepositoryRoot=$sdk",
    '-p:UseLocalCSweetWorkManagementContracts=true', "-p:CSweetWorkManagementContractsRepositoryRoot=$contracts",
    "-p:CSweetSourceRepositoriesRoot=$SourceRepositoriesRoot", "-p:CSweetGameDirectorRepositoryRoot=$GameDirectorRepositoryRoot")
$platform = @{
    'OrchestrationBaselineTests' = 16
    'WorkSchedulingTests' = 2
    'AgentWorkInboxTests' = 86
    'Lease_ExpiresAfterThreeMinutes' = 1
    'P5_all_active_plans_are_examined_across_two_pulses_without_a_pause' = 1
    'P2_stopped_prerequisite_holds_only_its_dependents_across_pages' = 2
    'AgentOnboardingRecoveryTests' = 5
    'P2_retained_queue_and_unrelated_completed_score_review' = 2
    # Keep restart, grant, evidence, QA and integration consumers of the scheduler in the gate.
    'ArtifactReviewReworkTests' = 12
    'ComputePreparationWaitTests' = 7
    'DecisionWakeTests' = 1
    'DeferredEvidenceTests' = 7
    'DeliveryDispatchRecoveryTests' = 9
    'ExecutorUpdateRecoveryTests' = 43
    'HierarchicalTaskRuntimeTests' = 19
    'IntegratedCandidateResubmissionTests' = 17
    'QaBrowserComputeWaitTests' = 14
    'QaDefectRecoveryTests' = 14
    'QaRecoveryEvidenceTests' = 10
    'QualityPublicationOutcomeTests' = 3
    'SprintCompletionWakeTests' = 1
    'TicketWorkflowTests' = 11
    'UpdatedReviewerRecoveryTests' = 11
    'WorkOrchestrationRetryTests' = 7
    'WorkstreamProfileDefinitionValidatorTests' = 6
    'ProjectDeliverySetupTests' = 10
    'AgentWorkstreamProfileActivationTests' = 6
    'WorkOrchestrationPolicyValidatorTests' = 18
    'Unsupported_nested_constraints' = 2
    'LifecycleReadinessTests' = 1
    'BootstrapTeamRosterTests' = 14
    'TrustedMergeOutputSurvivesPersistenceAndScopedBrokerRead' = 3
    'ProfileArtifactMetadataTests' = 9
    'WorkOutcomeTests' = 15
    'PlanningLifecycleJourneyTests' = 4
    'ProjectIntakeMigrationTests' = 2
    'Queue_policy_rejects_unrunnable_exits' = 1
    'Audit_pages_retained_pins' = 2
    'GameDeliveryProfileHostTests' = 2
    'P4_core_retains_provider_confirmation_before_returning_to_the_agent_host' = 2
    'P4_stage_facts_bind_exact_candidate_and_current_authority' = 9
    'P4_restart_reconciles_a_publication_without_repeating_an_unknown_effect' = 3
    'Review_lock_retry_preserves_direction_and_budget' = 12
    'Busy_inspection_resumes_the_saved_workspace_once' = 17
    'AgentWorkspaceBrokerTests' = 10
    'GitWorkspaceCapabilityHandlerTests' = 5
    'DeliveryComputeGenerationTests' = 10
    'Only_a_busy_QA_repository_inspection_spends_a_retry' = 7
    'DeliveryBuildRecoveryTests' = 6
    'ProjectPipelineTests' = 6
    'WorkspaceOperationDiagnosticsTests' = 10
    'P3_audio_choice' = 2
    'IncidentResolutionChoicesTests' = 6
    'Stale_answer_disables_the_old_menu' = 1
    'P3_retire_only_proven_completion_tracking' = 6
    'P3_answer_survives_delayed_reporting_and_only_its_current_commitment_can_continue' = 1
    'P3_two_questions_withdraw_only_the_changed_prerequisite' = 1
    'P3_stale_authority_or_source_cannot_apply_an_answer' = 2
    'Brick_review_submission' = 6
    'Brick_review_rechecks_execution_permission' = 3
    'Brick_document_requires_current_scoped_proof' = 8
    'Brick_review_repairs_only_the_result_once' = 2
    'Assigned_implementer_claims_the_first_dispatched_sprint_leaf' = 2
    'PreProjectBoardRecoveryResumesOnlyTheDeniedSpeakerAndAcceptsOneReply' = 3
    'Planning_reply_recovery_leases_the_updated_specialist_and_accepts_plain_text_once' = 5
    'Publication_rechecks_review_ownership_and_the_actual_edits_after_planning' = 1
}
if ($IncludePostgres) {
    $platform['ReviewPatchPublicationTests'] = 5
    $platform['OrchestrationIsolationPostgresTests'] = 1
    $platform['WorkOutcomePostgresTests'] = 3
    $platform['FreshPlanningPostgresJourneyTests'] = 3
    $platform['DeliveryCorrectionPostgresTests'] = 1
    $platform['HierarchicalDeliveryPostgresTests'] = 5
    $platform['WorkEvidencePostgresTests'] = 2
    $platform['WorkSchedulingPostgresTests'] = 11
    $platform['AgentPlatformEventDispatcherTests'] = 15
    $platform['Simultaneous_capacity_release_allows_one_durable_permit'] = 6
    $platform['DatabaseInsertFailureCannotBlockLongKeysOrPitchApprovalAndAcknowledgementReplayIsIdempotent'] = 1
    $platform['ComputePostgresTests.Concurrent_dispatch_claims_return_one_executable_packet'] = 1
    $platform['ComputePostgresTests.Concurrent_triggers_retry_to_one_reservation'] = 4
    $platform['ComputePostgresTests.VerifiedOfficeRecoversAcrossDatabaseReconnect'] = 2
    $platform['ComputePostgresTests.InventoryAndApprovalWakeSurviveDatabaseReconnect'] = 2
    $platform['ProjectHealthPostgresTests'] = 3
} else {
    Write-Host 'The concurrent PostgreSQL gate requires -IncludePostgres. This run covers portable checks only.'
}
$journeys = @{
    'P8_final_review_binds_the_full_request_after_restart' = 4
    'P8_managed_acceptance_uses_the_same_proof_as_direct_completion' = 1
    'Completed_work_reviews_only_current_evidence_once_across_restart' = 7
    'Retained_game_reconciles_verified_phases_once_after_restart' = 7
    'AuthorSource_access_follows_the_lease_and_recovers_the_original_stage_once' = 13
    'P3_manager_binds_only_the_reserved_direction_and_replays_once' = 2
    'Marcus_checks_the_stopped_session_then_asks_Gabriel_and_returns_to_the_pending_decision' = 2
    'P2_returned_plan_leases_beside_a_retained_fault' = 2
    'P7_reconciles_the_returned_register_without_duplicate_work' = 2
    'Breakout_setup_spike_and_provider_recipe' = 1
    'Prism_Breaker_first_epic_assigns' = 3
    'Prism_Breaker_exhausted_refinement' = 1
    'Prism_Breaker_reopened_Epic_2' = 2
    'Prism_Breaker_retained_planning_wait' = 1
    'Prism_Breaker_specialist_lease' = 4
    'Observed_incompatibility_stops_the_affected_planning_handoff' = 1
    'Planning_question_routes_to_the_team' = 3
    'Returned_plan_starts_third_sprint_and_leases_only_new_work_once' = 2
    'Qwen_saved_hold_recovers_only_schedulable_work_through_platform_preflight' = 7
    'Retained_correction_reaches_independent_QA_once_after_restart' = 10
    'Clarified_release_rejects_unverified_input' = 9
    'Clarified_release_reaches_acceptance' = 1
    'Existing_integration_conflict_recovers_once_after_restart' = 2
    'Browser_target_upgrade_resumes_attempt_two_once_and_hands_both_receipts_to_review' = 2
}
$game = ($journeys.Keys | Sort-Object | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
$platformSuites = @('P4_', 'Checkpoint_retry_publishes_once_and_preserves_review_evidence', 'WorkDispatchRecoveryTests', 'ProjectHealthTests', 'AgentCoordinationServiceTests', 'WorkDependencyDocumentTests',
    'TrustedMergeOutputSurvivesPersistenceAndScopedBrokerRead') +
    @($platform.Keys | Where-Object { $_.EndsWith('Tests') -or $_.StartsWith('ComputePostgresTests.') })
$platformFilter = ($platformSuites | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
$previousDeliveryDatabase = $env:CSWEET_EVENT_DELIVERY_TEST_DATABASE
$previousDatabase = $env:CSWEET_COMPUTE_TEST_DATABASE
try {
    if ($IncludePostgres) {
        $env:CSWEET_COMPUTE_TEST_DATABASE = $env:CSWEET_P2_DATABASE
        $env:CSWEET_EVENT_DELIVERY_TEST_DATABASE = $env:CSWEET_P2_DATABASE
    }
    Invoke-OrchestrationSuite 'CSweet.UnitTests' $platformFilter $platform
} finally {
    $env:CSWEET_COMPUTE_TEST_DATABASE = $previousDatabase
    $env:CSWEET_EVENT_DELIVERY_TEST_DATABASE = $previousDeliveryDatabase
}
Invoke-OrchestrationSuite 'CSweet.GameRoleWorkflow.Tests' "Category=AgentHarness&Category!=LiveModel&($game)" $journeys
Invoke-OrchestrationSuite 'CSweet.DeliveryWorkflow.Tests' 'FullyQualifiedName~AgentDeliveryJourneyTests&Category=AgentHarness&Category!=LiveModel' @{
    'Victor_waits_for_real_Office_capacity_then_claims_one_review_after_restart' = 3
    'Software_hold_survives_the_retry_deadline_and_resumes_one_review_on_receipt' = 2
    'Corrective_readiness_releases_only_the_replaced_undispatched_command_after_restart' = 10
    'Victor_retries_a_pinned_restore_with_the_owners_grant' = 2
    'Owner_recovers_a_scoped_restore_after_verified_dispatch_history' = 2
    'ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone' = 2
}
Write-Host 'Deterministic baseline passed. Live model and release trials are separate.'
