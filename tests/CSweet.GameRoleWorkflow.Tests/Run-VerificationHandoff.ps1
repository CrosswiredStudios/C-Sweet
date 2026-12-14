[CmdletBinding()]
param(
    [string] $ResultsDirectory = (Join-Path $PSScriptRoot 'TestResults'),
    [switch] $NoRestore
)
# The sender's real submitted revision and outcome cross the package boundary as JSON.
# Set CSWEET_RECORD_URL and CSWEET_RECORD_MODEL to also exercise both model decisions.
$ErrorActionPreference = 'Stop'
$repositories = Split-Path (Split-Path (Split-Path $PSScriptRoot))
$run = New-Item -ItemType Directory -Path (Join-Path $ResultsDirectory ([guid]::NewGuid().ToString('N')))
$previous = $env:CSWEET_RECORD_EXPORT
$live = $env:CSWEET_RECORD_URL -and $env:CSWEET_RECORD_MODEL
function Invoke-VerificationStage([string] $role, [string] $suite) {
    $repository = "CSweet.Agent.$role.VideoGame"
    $options = @('-c', 'Release', '-p:UseLocalCSweetAgentSdk=false', '-p:UseLocalCSweetWorkManagementContracts=false')
    if ($NoRestore) { $options += '--no-restore' }
    $filter = "Category=AgentHarness&FullyQualifiedName~$suite"
    if (-not $live) { $filter += '&FullyQualifiedName!~Live_' }
    Push-Location -LiteralPath (Join-Path $repositories $repository)
    try {
        dotnet test @options --filter $filter --results-directory $run.FullName --logger "trx;LogFileName=$role.trx"
    }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw "$suite failed. See $($run.FullName)." }
    $trx = [xml](Get-Content -LiteralPath (Join-Path $run.FullName "$role.trx") -Raw)
    $results = @($trx.SelectNodes("//*[local-name()='UnitTestResult']"))
    $expected = if ($live) { 4 } else { 3 }
    if ($results.Count -ne $expected -or @($results | Where-Object outcome -ne Passed).Count) {
        throw "$suite did not execute all $expected scenarios successfully."
    }
}
try {
    $env:CSWEET_RECORD_EXPORT = Join-Path $run.FullName 'submitted-record.json'
    Invoke-VerificationStage QA VerificationDeliveryTests
    if (-not (Test-Path -LiteralPath $env:CSWEET_RECORD_EXPORT)) { throw 'QA did not submit a record.' }
    Invoke-VerificationStage Producer VerificationReviewTests
}
finally {
    $env:CSWEET_RECORD_EXPORT = $previous
}
