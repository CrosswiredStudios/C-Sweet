#requires -Version 7.0
<#
.SYNOPSIS
Checks one supported annual release across TaxPrep and the Finance client.
Use public blank forms only. Run from a clean checkout with restored .NET dependencies.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$TaxPrepRoot,
    [string]$PublicForms,
    [switch]$DownloadPublicForms,
    [int]$Year = 2026,
    [string]$Python = 'python',
    [string]$PdfBoxJar,
    [string]$OpenTaxSolverArchive,
    [switch]$WindowsOcr,
    [switch]$LiveVision,
    [switch]$Browser,
    [switch]$PrintCheck,
    [ValidateRange(1, 4)][int]$KitWorkers = 1,
    [switch]$SkipClientBuild
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $TaxPrepRoot).Path
$root = Split-Path $PSScriptRoot -Parent
foreach ($file in 'CSweet.TaxEngine.Calculations.csproj', 'Itemization.cs', 'BankInterest.cs', 'PassiveLoss.cs', 'PartnerLossLimit.cs', 'MemberDeduction.cs') {
    $relative = "src/CSweet.TaxEngine.Calculations/$file"
    $clientCode = [IO.File]::ReadAllText((Join-Path $root $relative)).ReplaceLineEndings()
    $agentCode = [IO.File]::ReadAllText((Join-Path $source $relative)).ReplaceLineEndings()
    if ($clientCode -cne $agentCode) { throw "Different calculation sources in $relative. Run TaxEngine scripts/sync-calculations.py." }
}
if ($OpenTaxSolverArchive) {
    if ($Year -ne 2025) { throw 'The household comparison covers the 2025 edition only.' }
    $OpenTaxSolverArchive = (Resolve-Path -LiteralPath $OpenTaxSolverArchive -ErrorAction Stop).Path
}
$prior = $env:CSWEET_TEST_PACKET_DIR
$oldOcr = $env:CSWEET_TAX_FIXTURE_OCR
$oldLinkedOcr = $env:CSWEET_TAX_LINKED_OCR_2025
$oldOcr2026 = $env:CSWEET_TAX_FIXTURE_OCR_2026
$oldWageDirectory = $env:CSWEET_TEST_WAGE_PDF_DIR
$oldWageHandoff = $env:CSWEET_TEST_WAGE_HANDOFF_DIR
if ($WindowsOcr -and !$IsWindows) { throw 'The OCR fixtures require Windows.' }
$network = $env:CSWEET_TAX_DEMO
$live = $env:CSWEET_TAX_VISION_URL
$oldLiveHandoff = $env:CSWEET_TAX_LIVE_HANDOFF_2025
if ($LiveVision) {
    $endpoint = $null
    if (![Uri]::TryCreate($live, [UriKind]::Absolute, [ref]$endpoint) -or !$endpoint.IsLoopback -or
        $endpoint.Scheme -notin 'http','https' -or $endpoint.UserInfo -or
        [string]::IsNullOrWhiteSpace($env:CSWEET_TAX_VISION_MODEL)) {
        throw 'Set CSWEET_TAX_VISION_URL to a loopback chat completions URL and CSWEET_TAX_VISION_MODEL to a local vision model.'
    }
}
# Only editions with a reviewed form implementation may run this release check.
if ($Year -notin 2025, 2026) { throw 'Missing reviewed return generator for the selected edition.' }
if ($Year -ne 2025 -and ($Browser -or $PrintCheck)) { throw 'Browser and print checks require the 2025 official forms guide.' }
if (!$PublicForms) { $PublicForms = Join-Path $root "artifacts/public-forms/$Year" }
& $Python (Join-Path $root 'scripts/test-fetch-return-sources.py')
if ($LASTEXITCODE) { throw 'Public form cache tests failed.' }
& $Python (Join-Path $root 'scripts/test-tax-rollover.py')
if ($LASTEXITCODE) { throw 'Annual inventory checks failed.' }
& $Python (Join-Path $root 'scripts/test-return-form-comparison.py')
if ($LASTEXITCODE) { throw 'Annual field comparison checks failed.' }
$fetch = @("--year", $Year, "--output", $PublicForms)
if (!$DownloadPublicForms) { $fetch += '--offline' }
& $Python (Join-Path $root 'scripts/fetch-return-sources.py') @fetch
if ($LASTEXITCODE) { throw 'Public form source verification failed.' }
$forms = (Resolve-Path -LiteralPath $PublicForms).Path
$edition = Join-Path $source "src/CSweet.Agent.Finance.TaxPrep/Rules/$Year.json"
$run = Join-Path $root "artifacts/tax-editions/$Year/$([guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory($run)
$env:CSWEET_TEST_PACKET_DIR = $run
$env:CSWEET_TAX_DEMO = $null
if (!$LiveVision) { $env:CSWEET_TAX_VISION_URL = $null }
$env:CSWEET_TAX_LIVE_HANDOFF_2025 = $null
$flags = @('--no-restore', '-c', 'Release', '-p:UseSharedCompilation=false', '-m:3')
# Never switch to a stale default Release binary when reusing the last edition build.
$flags += '-p:BaseOutputPath=bin/TaxEdition/'
if ($SkipClientBuild) { $flags += '--no-build' }
Push-Location $root
try {
    $env:CSWEET_TAX_FIXTURE_OCR = $null
    $env:CSWEET_TAX_LINKED_OCR_2025 = $null
    $env:CSWEET_TAX_FIXTURE_OCR_2026 = $null
    $env:CSWEET_TEST_WAGE_PDF_DIR = $null
    $env:CSWEET_TEST_WAGE_HANDOFF_DIR = $null
    if ($WindowsOcr) {
        $scan = & powershell.exe -NoProfile -NonInteractive -File (Join-Path $source 'scripts/Read-SyntheticW2.ps1') -Year $Year
        if ($LASTEXITCODE) { throw 'Windows OCR fixture failed' }
        if (($scan | ConvertFrom-Json).proposal.taxYear -ne $Year) { throw 'Wrong OCR fixture year' }
        $ocrFile = Join-Path $run 'ocr.json'
        $scan | Set-Content $ocrFile -Encoding utf8NoBOM
        if ($Year -eq 2025) {
            $env:CSWEET_TAX_FIXTURE_OCR = $ocrFile
            $linked = & powershell.exe -NoProfile -NonInteractive -File (Join-Path $source 'scripts/Read-SyntheticW2.ps1') -Year $Year -LinkedHousehold
            if ($LASTEXITCODE -or ($linked | ConvertFrom-Json).proposal.taxYear -ne $Year) {
                throw 'Linked household OCR fixture failed'
            }
            $env:CSWEET_TAX_LINKED_OCR_2025 = Join-Path $run 'linked-ocr.json'
            $linked | Set-Content $env:CSWEET_TAX_LINKED_OCR_2025 -Encoding utf8NoBOM
        }
        else { $env:CSWEET_TAX_FIXTURE_OCR_2026 = $ocrFile }
    }
    & $Python scripts/sync-return-checks.py $edition --year $Year
    if ($LASTEXITCODE) { throw 'Client rule mismatch' }
    $table = if ($Year -eq 2025) { 'ca540-taxtable.pdf' } else { '540-taxtable.pdf' }
    if ($Year -eq 2025) {
        & $Python (Join-Path $source 'scripts/build-federal-table.py') (Join-Path $forms 'p1040.pdf') --check
        if ($LASTEXITCODE) { throw 'Federal tax table mismatch' }
        & $Python (Join-Path $source 'scripts/build-residential-table.py') (Join-Path $forms 'p946.pdf') --check
        if ($LASTEXITCODE) { throw 'Residential Table A-6 mismatch' }
        & $Python scripts/test-partnership-review.py
        if ($LASTEXITCODE) { throw 'Partnership review edition tests failed.' }
        & $Python scripts/test-print-assembly.py
        if ($LASTEXITCODE) { throw 'Annual return assembly checks failed.' }
        & $Python scripts/build-official-kit.py $forms $source --check
        if ($LASTEXITCODE) { throw '2025 original forms, fields or reference tables changed' }
    } elseif ($Year -eq 2026) {
        & $Python scripts/test-wage-profile.py
        if ($LASTEXITCODE) { throw 'Annual wage profile checks failed.' }
        & $Python scripts/build-wage-draft.py (Join-Path $forms 'f1040.pdf') (Join-Path $forms 'p1040.pdf') --check
        if ($LASTEXITCODE) { throw '2026 wage form or tax table mismatch' }
        $wages = Join-Path $run 'wage-drafts'
        [void][IO.Directory]::CreateDirectory($wages)
        $env:CSWEET_TEST_WAGE_PDF_DIR = $wages
    }
    & $Python (Join-Path $source 'scripts/build-california-table.py') (Join-Path $forms $table) --check
    if ($LASTEXITCODE) { throw 'California tax table mismatch' }
    & $Python scripts/build-return-forms.py $forms --check --year $Year
    if ($LASTEXITCODE) { throw 'Public form or template mismatch' }
    $tests = Join-Path $source 'tests/CSweet.Agent.Finance.TaxPrep.Tests/CSweet.Agent.Finance.TaxPrep.Tests.csproj'
    # Manifest tests resolve the agent source by walking up from the build directory.
    $agentBuild = Join-Path $source "artifacts/tax-editions/$Year/$(Split-Path $run -Leaf)"
    dotnet test $tests -c Release --artifacts-path $agentBuild -p:UseLocalCSweetAgentSdk=false -p:UseSharedCompilation=false --logger 'trx;LogFileName=agent.trx' --results-directory $run
    if ($LASTEXITCODE) { throw 'Agent test failure' }
    $expected = if ($Year -eq 2025) { "forms-household25.txt" } else { "forms-household.txt" }
    if (!(Test-Path "$run/$expected")) { throw 'No cross-repository draft produced' }
    if ($Year -eq 2025 -and $LiveVision) { $env:CSWEET_TAX_LIVE_HANDOFF_2025 = '1' }
    if ($Year -eq 2026 -and ($WindowsOcr -or $LiveVision)) {
        if (!(Test-Path -LiteralPath (Join-Path $wages 'synthetic-worksheet.txt') -PathType Leaf)) {
            throw 'No confirmed 2026 worksheet was produced from the synthetic photo.'
        }
        $env:CSWEET_TEST_WAGE_HANDOFF_DIR = $wages
    }
    dotnet test tests/CSweet.UnitTests @flags --filter 'FullyQualifiedName~FinanceWorkspace|FullyQualifiedName~Finance2025' --logger 'trx;LogFileName=client.trx' --results-directory $run
    if ($LASTEXITCODE) { throw 'Client test failure' }
    & $Python scripts/verify-return-forms.py $run --year $Year
    if ($LASTEXITCODE) { throw 'Draft verification failed' }
    if ($Year -eq 2025) {
        $options = @()
        if ($WindowsOcr) { $options += '--windows-ocr' }
        if ($LiveVision) { $options += '--live-vision' }
        if (($WindowsOcr -or $LiveVision) -and $Browser -and $PrintCheck) {
            $fixture = Join-Path $source 'tests/CSweet.Agent.Finance.TaxPrep.Tests/synthetic-wages-linked-2025.png'
            $options += @('--linked-w2', $fixture)
        }
        if ($Browser) { $options += '--browser' }
        if ($PrintCheck) { $options += '--print-check' }
        if ($PdfBoxJar) { $options += @('--pdfbox', $PdfBoxJar) }
        if ($OpenTaxSolverArchive) { $options += @('--open-tax-solver-archive', $OpenTaxSolverArchive) }
        & $Python scripts/verify-official-kit.py $run $forms --workers $KitWorkers @options
        if ($LASTEXITCODE) { throw 'Original forms transfer verification failed' }
    } elseif ($Year -eq 2026) {
        $options = @()
        if ($WindowsOcr -or $LiveVision) { $options += '--handoff' }
        & $Python scripts/verify-wage-draft.py $wages @options
        if ($LASTEXITCODE) { throw '2026 synthetic wage draft verification failed' }
    }
    Write-Output "Local release checks passed. Synthetic evidence in $run"
} finally {
    Pop-Location
    $env:CSWEET_TAX_FIXTURE_OCR = $oldOcr
    $env:CSWEET_TAX_LINKED_OCR_2025 = $oldLinkedOcr
    $env:CSWEET_TAX_FIXTURE_OCR_2026 = $oldOcr2026
    $env:CSWEET_TEST_WAGE_PDF_DIR = $oldWageDirectory
    $env:CSWEET_TEST_WAGE_HANDOFF_DIR = $oldWageHandoff
    $env:CSWEET_TEST_PACKET_DIR = $prior
    $env:CSWEET_TAX_DEMO = $network
    $env:CSWEET_TAX_VISION_URL = $live
    $env:CSWEET_TAX_LIVE_HANDOFF_2025 = $oldLiveHandoff
}
