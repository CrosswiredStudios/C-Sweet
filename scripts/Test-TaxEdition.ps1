#requires -Version 7.0
<#
.SYNOPSIS
Checks one supported annual release across TaxPrep and the Finance client.
Use public blank forms only. Run from a clean checkout with restored .NET dependencies.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$TaxPrepRoot,
    [Parameter(Mandatory)][string]$PublicForms,
    [int]$Year = 2026,
    [string]$Python = 'python',
    [switch]$SkipClientBuild
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $TaxPrepRoot).Path
$forms = (Resolve-Path -LiteralPath $PublicForms).Path
$root = Split-Path $PSScriptRoot -Parent
$prior = $env:CSWEET_TEST_PACKET_DIR
$network = $env:CSWEET_TAX_DEMO
$live = $env:CSWEET_TAX_VISION_URL
# Only editions with a reviewed form implementation may run this release check.
if ($Year -ne 2026) { throw 'Missing reviewed return generator for the selected edition.' }
$edition = Join-Path $source "src/CSweet.Agent.Finance.TaxPrep/Rules/$Year.json"
$run = Join-Path $root "artifacts/tax-editions/$Year/$([guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($run)
$env:CSWEET_TEST_PACKET_DIR = $run
$env:CSWEET_TAX_DEMO = $null
$env:CSWEET_TAX_VISION_URL = $null
$flags = @('--no-restore', '-c', 'Release', '-p:UseSharedCompilation=false', '-m:3')
if ($SkipClientBuild) { $flags += '--no-build' }
Push-Location $root
try {
    & $Python scripts/sync-return-checks.py $edition --year $Year
    if ($LASTEXITCODE) { throw 'Client rule mismatch' }
    & $Python (Join-Path $source 'scripts/build-california-table.py') (Join-Path $forms '540-taxtable.pdf') --check
    if ($LASTEXITCODE) { throw 'California tax table mismatch' }
    & $Python scripts/build-return-forms.py $forms --check
    if ($LASTEXITCODE) { throw 'Public form or template mismatch' }
    $tests = Join-Path $source 'tests/CSweet.Agent.Finance.TaxPrep.Tests/CSweet.Agent.Finance.TaxPrep.Tests.csproj'
    # Manifest tests resolve the agent source by walking up from the build directory.
    $agentBuild = Join-Path $source "artifacts/tax-editions/$Year/$(Split-Path $run -Leaf)"
    dotnet test $tests -c Release --artifacts-path $agentBuild -p:UseLocalCSweetAgentSdk=false -p:UseSharedCompilation=false --logger 'trx;LogFileName=agent.trx' --results-directory $run
    if ($LASTEXITCODE) { throw 'Agent test failure' }
    if (!(Test-Path "$run/forms-household.txt")) { throw 'No cross-repository draft produced' }
    dotnet test tests/CSweet.UnitTests @flags --filter 'FullyQualifiedName~FinanceWorkspace' --logger 'trx;LogFileName=client.trx' --results-directory $run
    if ($LASTEXITCODE) { throw 'Client test failure' }
    & $Python scripts/verify-return-forms.py $run
    if ($LASTEXITCODE) { throw 'Draft verification failed' }
    Write-Output "Local release checks passed. Synthetic evidence in $run"
} finally {
    Pop-Location
    $env:CSWEET_TEST_PACKET_DIR = $prior
    $env:CSWEET_TAX_DEMO = $network
    $env:CSWEET_TAX_VISION_URL = $live
}
