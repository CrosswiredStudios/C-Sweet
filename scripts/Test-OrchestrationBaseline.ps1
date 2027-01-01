[CmdletBinding()]
param(
    [string]$SourceRepositoriesRoot = (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent),
    [string]$GameDirectorRepositoryRoot = '',
    [string]$RestoreSource = '',
    [string]$RestoreConfigFile = '',
    [string]$WorkflowBuild = '',
    [switch]$IncludePostgres,
    [switch]$PackageOnly
)

$ErrorActionPreference = 'Stop'
$packageHashes = @{}
if ($PackageOnly -and $WorkflowBuild) {
    & (Join-Path $PSScriptRoot 'Assert-OrchestrationPackageReferences.ps1') -Directory $WorkflowBuild
    # Local candidates can share an unpublished version. Never mix their assemblies.
    foreach ($name in 'CSweet.Agent.SDK','CSweet.Agent.Testing','CSweet.WorkManagement.Contracts') {
        $packageHashes[$name] = (Get-FileHash -LiteralPath (Join-Path $WorkflowBuild "$name.dll")).Hash
    }
}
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
    if ($name -eq 'QA.VideoGame' -and $env:CSweetGameQARepositoryRoot) {
        $agents += $env:CSweetGameQARepositoryRoot
    } elseif ($name -eq 'Producer.VideoGame' -and $env:CSweetGameProducerRepositoryRoot) {
        $agents += $env:CSweetGameProducerRepositoryRoot
    } elseif ($name -eq 'TechnicalDirector.VideoGame' -and $env:CSweetGameTechnicalDirectorRepositoryRoot) {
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
        if ($packageHashes.ContainsKey($name) -and
            (Get-FileHash -LiteralPath (Join-Path $directory "$name.dll")).Hash -ne $packageHashes[$name]) {
            throw "$name $actual differs from the frozen workflow assembly at $directory"
        }
    }
}

function Invoke-OrchestrationSuite([string]$project, [string]$filter, [hashtable]$expected) {
    $suite = Join-Path $root "tests/$project"
    if ($project -eq 'CSweet.GameRoleWorkflow.Tests' -and $WorkflowBuild) {
        $bin = (Resolve-Path -LiteralPath $WorkflowBuild).Path
        Assert-WorkPackages $bin
        & dotnet test (Join-Path $bin "$project.dll") --filter $filter --results-directory $run --logger "trx;LogFileName=$project.trx"
    } else {
        # A delivery rebuild also builds platform tests. Give each run its own
        # outputs so another test host cannot lock or replace these assemblies.
        $build = Join-Path $run 'build'
        $bin = Join-Path $build "bin/$project/release"
        & dotnet test $suite @common --artifacts-path $build --filter $filter --logger "trx;LogFileName=$project.trx"
    }
    if ($LASTEXITCODE -ne 0) { throw "$project failed. Inspect $run before proceeding." }
    if ($PackageOnly) {
        & (Join-Path $PSScriptRoot 'Assert-OrchestrationPackageReferences.ps1') -Directory $bin
    }
    Assert-WorkPackages $bin
    if ($project -in 'CSweet.GameRoleWorkflow.Tests','CSweet.DeliveryWorkflow.Tests') {
        foreach ($agent in $agents) {
            $name = Split-Path $agent -Leaf
            $manifest = Get-Content -LiteralPath (Join-Path $agent 'csweet-plugin.json') -Raw | ConvertFrom-Json
            if ($agent -eq $env:CSweetGameTechnicalDirectorRepositoryRoot) { $name = 'CSweet.Agent.TechnicalDirector.VideoGame' }
            if ($agent -eq $env:CSweetGameProducerRepositoryRoot) { $name = 'CSweet.Agent.Producer.VideoGame' }
            if ($agent -eq $env:CSweetGameQARepositoryRoot) { $name = 'CSweet.Agent.QA.VideoGame' }
            if ($name -notin 'CSweet.Agent.QA.VideoGame','CSweet.Agent.Producer.VideoGame','CSweet.Agent.TechnicalDirector.VideoGame') { continue }
            if ($project -eq 'CSweet.DeliveryWorkflow.Tests' -and $name -eq 'CSweet.Agent.Producer.VideoGame') { continue }
            if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $bin "$name.dll")).Version.ToString(3) -ne $manifest.version) {
                throw "Mismatched $name assembly for $project."
            }
        }
        (Get-FileHash -LiteralPath (Join-Path $bin "$project.dll")).Hash | Set-Content (Join-Path $run "$project.sha256")
    }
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

$localReferences = if ($PackageOnly) { 'false' } else { 'true' }
$common += @("-p:UseLocalCSweetAgentSdk=$localReferences", "-p:CSweetAgentSdkRepositoryRoot=$sdk",
    "-p:UseLocalCSweetWorkManagementContracts=$localReferences", "-p:CSweetWorkManagementContractsRepositoryRoot=$contracts",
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
    'WorkOutcomeTests' = 17
    'PlanningLifecycleJourneyTests' = 10
    'O1_duplicate_trigger_preserves_two_identical_monthly_assignments' = 7
    'G1_create_permission_cannot_publish_on_behalf_of_the_resolution_owner' = 1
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
    $platform['ResolutionOwnershipPostgresTests'] = 9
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
    # Regressions from the full game workflow suite, including each retained-work and restart variant.
    'Related_planning_questions_remain_owned_without_blocking_the_first_ticket' = 1
    'Unassigned_planning_check_survives_restart_without_commissioning_unrelated_work' = 1
    'Unsupported_answer_cannot_erase_a_deferred_decision_on_restart' = 3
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
    'P8_final_review_binds_the_full_request_after_restart' = 4
    'P8_managed_acceptance_uses_the_same_proof_as_direct_completion' = 1
    'Completed_work_reviews_only_current_evidence_once_across_restart' = 7
    'Retained_game_reconciles_verified_phases_once_after_restart' = 7
    'AuthorSource_access_follows_the_lease_and_recovers_the_original_stage_once' = 13
    'P3_manager_binds_only_the_reserved_direction_and_replays_once' = 2
    'Marcus_checks_the_stopped_session_then_asks_Gabriel_and_returns_to_the_pending_decision' = 2
    'P2_returned_plan_leases_beside_a_retained_fault' = 2
    'G2_approval_does_not_override_required_independent_reviews' = 4
    'G2_an_open_scoring_decision_allows_the_independent_guide' = 2
    'G2_schedule_checks_an_ambiguous_hold_against_the_reserved_result' = 2
    'G2_an_unmatched_candidate_cannot_supply_a_reused_review' = 2
    'G2_reuse_independently_verified_controls_and_correct_only_scoring' = 2
    'G2_repair_an_invented_condition_without_reopening_the_other_guide' = 2
    'G2_two_copies_of_one_result_do_not_replace_the_missing_result' = 2
    'S2_unit_checks_do_not_substitute_for_the_integrated_price' = 4
    'R2_review_reads_the_omitted_question_or_holds_for_access' = 4
    'R2_review_recovers_once_after_access_returns' = 2
    'R2_recorded_change_between_months' = 1
    'C2_only_current_audio_can_complete_the_approved_text' = 4
    'C2_return_to_first_rejected_draft_after_an_intervening_revision_blocks_before_publication' = 2
    'A2_an_invented_offer_returns_to_the_author' = 2
    'A2_declined_offer_preserves_the_required_quote_count' = 4
    'O2_a_missing_feed_cannot_inherit_zero_changes' = 4
    'O2_missing_file_does_not_establish_its_history' = 2
    'O2_joint_report_needs_a_new_revision' = 3
    'P2_owner_receives_only_the_material_decision' = 4
    'X2_changed_research_brief_invalidates_the_first_verdict' = 2
    'Phase2_document_decision_reuses_exact_final_review' = 12
    'Phase2_conflicting_corrections_repeat_a_rejected_document' = 1
    'Phase2_scoped_files_retain_the_rejected_revisions' = 1
    'Phase2_monthly_export_does_not_establish_current_service_health' = 1
    'Inaccurate_deliveries_fail_independent_inspection' = 29
    'Phase2_correct_rate_does_not_authorize_an_invented_trigger' = 1
    'Phase2_recheck_source_disagreements_against_actual_submissions' = 1
    'Phase2_retained_comparison_keeps_both_requirements_and_rejects_repeated_inventions' = 1
    'Phase2_review_metadata_and_earlier_findings_are_not_requested_outputs' = 1
    'Phase2_unknown_prior_values_and_assumed_functions_cannot_pass_on_topic_alone' = 1
    'X2_large_return_keeps_the_confirmed_reference_out_of_repair' = 2
    'G1_approved_action_survives_repair_of_an_invented_function' = 2
    'P7_reconciles_the_returned_register_without_duplicate_work' = 3
    'G1_one_finding_reaches_two_document_assignments_after_restart' = 2
    'G1_approved_passages_reach_independent_assignments_after_restart' = 2
    'C1_rejected_translation_returns_to_the_assigned_author_after_restart' = 2
    'C1_rejected_translation_preserves_earlier_objections_after_a_second_review' = 2
    'C1_rejected_translation_cannot_be_resubmitted_unchanged' = 2
    'Returned_analysis_keeps_the_source_period_and_edit_boundary' = 8
    'S1_module_contributions_exclude_competing_edits' = 4
    'C1_O1_distinct_sources_survive_identical_titles_and_redelivery' = 8
    'P1_authorized_reference_needs_no_business_work' = 2
    'X1_owner_clarifies_only_the_unresolved_legacy_reference' = 2
    'X1_reopen_only_the_ambiguous_reference_after_authorized_clarification' = 1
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
    'Qwen_estimate_resumes_on_QA_hire_and_preserves_the_owner_offer' = 5
    'Retained_correction_reaches_independent_QA_once_after_restart' = 10
    'Clarified_release_rejects_unverified_input' = 9
    'Clarified_release_reaches_acceptance' = 1
    'Existing_integration_conflict_recovers_once_after_restart' = 2
    'Browser_target_upgrade_resumes_attempt_two_once_and_hands_both_receipts_to_review' = 2
}
if ($IncludePostgres) {
    $journeys['G1_postgres_delivery_fences_the_former_writer'] = 2
}
$game = ($journeys.Keys | Sort-Object | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
$platformSuites = @('P4_', 'Checkpoint_retry_publishes_once_and_preserves_review_evidence', 'WorkDispatchRecoveryTests', 'ProjectHealthTests', 'AgentCoordinationServiceTests', 'WorkDependencyDocumentTests',
    'TrustedMergeOutputSurvivesPersistenceAndScopedBrokerRead') +
    @($platform.Keys | Where-Object { $_.EndsWith('Tests') -or $_.StartsWith('ComputePostgresTests.') -or
        $_.StartsWith('O1_') -or $_.StartsWith('G1_') })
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
# Check the independent inspection rules alongside the agent callbacks.
# Their hostile document examples are validator tests, not agent deliveries.
$inspections = @('R2_recorded_change_between_months','Inaccurate_deliveries_fail_independent_inspection',
    'Phase2_conflicting_corrections_repeat_a_rejected_document','Phase2_scoped_files_retain_the_rejected_revisions',
    'Phase2_monthly_export_does_not_establish_current_service_health',
    'Phase2_correct_rate_does_not_authorize_an_invented_trigger',
    'Phase2_recheck_source_disagreements_against_actual_submissions',
    'Phase2_retained_comparison_keeps_both_requirements_and_rejects_repeated_inventions',
    'Phase2_review_metadata_and_earlier_findings_are_not_requested_outputs',
    'Phase2_unknown_prior_values_and_assumed_functions_cannot_pass_on_topic_alone') |
    ForEach-Object { "FullyQualifiedName~.$_" }
$inspections = $inspections -join '|'
Invoke-OrchestrationSuite 'CSweet.GameRoleWorkflow.Tests' "Category!=LiveModel&((Category=AgentHarness&($game))|($inspections))" $journeys
Invoke-OrchestrationSuite 'CSweet.DeliveryWorkflow.Tests' 'FullyQualifiedName~AgentDeliveryJourneyTests&Category=AgentHarness&Category!=LiveModel' @{
    'Victor_waits_for_real_Office_capacity_then_claims_one_review_after_restart' = 3
    'Software_hold_survives_the_retry_deadline_and_resumes_one_review_on_receipt' = 2
    'Corrective_readiness_releases_only_the_replaced_undispatched_command_after_restart' = 10
    'Victor_retries_a_pinned_restore_with_the_owners_grant' = 2
    'Owner_recovers_a_scoped_restore_after_verified_dispatch_history' = 2
    'ReviewCorrectionRealIntegrationFailedQaReviewedReworkAndPassedQaReachDone' = 2
}
Write-Host 'Deterministic baseline passed. Live model and release trials are separate.'
