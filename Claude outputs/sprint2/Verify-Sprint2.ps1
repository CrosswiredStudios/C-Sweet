# Verifies the Neon Breaker Sprint 2 handoff fix on this machine.
# Stashes (does not delete) Codex's uncommitted copies, checks out the reviewed branches,
# runs the Producer and Technical Director tests and the game-role journey harness.
$ErrorActionPreference = 'Continue'
$branch = 'claude/neon-breaker-sprint2-handoff'
$gh = 'C:\Users\PC\Documents\GitHub'
$out = Join-Path $gh 'csweet\Claude outputs\sprint2'
Start-Transcript -Path (Join-Path $out 'verify.log') -Force | Out-Null

function Step($name) { Write-Host "`n===== $name =====" }

Step 'csweet: stash Codex copies and check out the branch'
Set-Location (Join-Path $gh 'csweet')
git stash push -u -m 'codex sprint2 draft (superseded by claude/neon-breaker-sprint2-handoff)' -- `
  src/CSweet.AgentHost/Broker/ArtifactCapabilityHandler.cs src/CSweet.AgentHost/Broker/McpToolCatalog.cs `
  src/CSweet.Infrastructure/Core/ArtifactDocumentService.cs src/CSweet.Infrastructure/Persistence/CoreConfigurations.cs `
  src/CSweet.Infrastructure/Persistence/Migrations/CSweetDbContextModelSnapshot.cs `
  src/CSweet.Infrastructure/Persistence/Migrations/20261209000100_UnboundDocumentContent.cs `
  src/CSweet.Infrastructure/PersonalAssistant/RepositoryOnboardingService.cs `
  tests/CSweet.GameRoleWorkflow.Tests/FreshTeamSprintJourneyTests.cs tests/CSweet.GameRoleWorkflow.Tests/FreshTeamSprintPlatform.cs
git fetch origin $branch
git checkout -B $branch "origin/$branch"
git log --oneline -1

foreach ($repo in 'CSweet.Agent.Producer.VideoGame','CSweet.Agent.TechnicalDirector.VideoGame') {
  Step "${repo}: stash Codex copies and check out the branch"
  Set-Location (Join-Path $gh $repo)
  git stash push -u -m 'codex sprint2 draft (superseded)'
  git fetch origin $branch
  git checkout -B $branch "origin/$branch"
  git log --oneline -1
  Step "${repo}: tests"
  dotnet test -p:UseLocalCSweetAgentSdk=false -p:UseLocalCSweetWorkManagementContracts=false 2>&1 |
    Tee-Object -FilePath (Join-Path $out "$repo-tests.log") | Select-String -Pattern 'Passed!|Failed!|error CS| Failed '
}

Step 'Journey harness (FreshTeamSprintJourneyTests)'
Set-Location (Join-Path $gh 'csweet')
dotnet test tests/CSweet.GameRoleWorkflow.Tests "-p:CSweetGameDirectorRepositoryRoot=D:\Repositories\Csweet.Agent.Director.VideoGame" `
  --filter 'FullyQualifiedName~FreshTeamSprintJourneyTests' 2>&1 |
  Tee-Object -FilePath (Join-Path $out 'harness.log') | Select-String -Pattern 'Passed!|Failed!|error CS|\[FAIL\]'

Step 'Done'
Stop-Transcript | Out-Null
