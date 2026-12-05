[CmdletBinding()]
param(
    [Parameter(Mandatory)][uri] $Endpoint,
    [Parameter(Mandatory)][string] $Model,
    [string] $ResultsDirectory = (Join-Path $PSScriptRoot 'TestResults')
)
$ErrorActionPreference = 'Stop'
$repositories = Split-Path (Split-Path (Split-Path $PSScriptRoot))
$author = Join-Path $repositories 'CSweet.Agent.Engineer.VideoGame/tests/CSweet.Agent.Engineer.VideoGame.Tests'
$reviewer = Join-Path $repositories 'CSweet.Agent.TechnicalDirector.VideoGame/tests/CSweet.Agent.TechnicalDirector.VideoGame.Tests'
$run = New-Item -ItemType Directory -Path (Join-Path $ResultsDirectory ([guid]::NewGuid().ToString('N'))) -Force
$settings = @{ CSWEET_PROOF_URL = $Endpoint.AbsoluteUri; CSWEET_PROOF_MODEL = $Model
    CSWEET_REVIEW_MODEL_URL = $Endpoint.AbsoluteUri; CSWEET_REVIEW_MODEL = $Model
    CSWEET_INVOICE_HANDOFF = (Join-Path $run.FullName 'publication.json') }
$previous = @{}
function Invoke-InvoiceStage($project, $test, $file) {
    dotnet test $project --filter "FullyQualifiedName~$test" --results-directory $run.FullName --logger "trx;LogFileName=$file"
    if ($LASTEXITCODE -ne 0) { throw "$test failed. See $($run.FullName)." }
    $trx = [xml](Get-Content -LiteralPath (Join-Path $run.FullName $file) -Raw)
    $result = @($trx.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($result.Count -ne 1 -or $result[0].outcome -ne 'Passed') { throw "$test did not execute." }
}
try {
    foreach ($key in $settings.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $settings[$key])
    }
    Invoke-InvoiceStage $author 'Live_invoice_implementation_and_checks' 'author.trx'
    Invoke-InvoiceStage $reviewer 'Live_review_of_published_invoice' 'review.trx'
    $review = [xml](Get-Content -LiteralPath (Join-Path $run.FullName 'review.trx') -Raw)
    $decision = $review.SelectSingleNode("//*[local-name()='UnitTestResult']//*[local-name()='StdOut']").InnerText.Trim() | ConvertFrom-Json
    $decision | Select-Object source, target, OutcomeCode, Summary
    Write-Host "Run evidence in $($run.FullName)"
}
finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
