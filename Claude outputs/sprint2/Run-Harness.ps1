# Runs the game-role journey harness without touching the running C-Sweet instance's bin folders.
$out = 'C:\Users\PC\Documents\GitHub\csweet\Claude outputs\sprint2'
Set-Location 'C:\Users\PC\Documents\GitHub\csweet'
dotnet test tests/CSweet.GameRoleWorkflow.Tests --artifacts-path C:\Temp\csweet-harness `
  "-p:CSweetGameDirectorRepositoryRoot=D:\Repositories\Csweet.Agent.Director.VideoGame" `
  --filter 'FullyQualifiedName~FreshTeamSprintJourneyTests' --logger 'trx;LogFileName=harness.trx' --results-directory $out 2>&1 |
  Out-File -Encoding utf8 (Join-Path $out 'harness.log')
Select-String -Path (Join-Path $out 'harness.log') -Pattern 'Passed!|Failed!|error CS|\[FAIL\]'
