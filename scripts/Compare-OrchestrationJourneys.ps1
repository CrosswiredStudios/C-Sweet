# Compare matched inputs only after each live run passes its own strict playback.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$First,
    [Parameter(Mandatory)][string]$FirstReplay,
    [Parameter(Mandatory)][string]$Second,
    [Parameter(Mandatory)][string]$SecondReplay
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Read-InitialRequest([string]$Directory, [string]$CaseId, [string]$Model) {
    if ($CaseId -cnotmatch '^[a-zA-Z0-9_-]+$') { throw 'Unexpected case key' }
    $file = Join-Path $Directory "$CaseId-001.request.json"
    $request = [Text.Json.JsonDocument]::Parse([string](Get-Content -Raw -LiteralPath $file))
    try {
        $fields = @($request.RootElement.EnumerateObject())
        $selector = @($fields | Where-Object Name -CEQ 'model')
        if ($selector.Count -ne 1 -or $selector[0].Value.GetString() -cne $Model) { throw "Wrong model for $CaseId" }
        # Preserve exact nested JSON including sampling options, tool arguments and prompt text.
        ($fields | Where-Object Name -CNE 'model' | ForEach-Object { $_.ToString() }) -join ","
    } finally { $request.Dispose() }
}

$verify = Join-Path $PSScriptRoot 'Compare-OrchestrationReceipts.ps1'
& $verify -Live $First -Recorded $FirstReplay | Write-Verbose
& $verify -Live $Second -Recorded $SecondReplay | Write-Verbose
$left,$right = foreach ($path in $First,$Second) {
    Get-Content -LiteralPath (Join-Path $path 'manifest.json') -Raw | ConvertFrom-Json
}
if (!$left.model -or !$right.model -or $left.model -ieq $right.model -or
    $left.route -cne $right.route -or ($left.cases -join ',') -cne ($right.cases -join ',') -or
    ($left.assemblies | ConvertTo-Json -Depth 20 -Compress) -cne ($right.assemblies | ConvertTo-Json -Depth 20 -Compress)) {
    throw 'Use different models on the same route, build and cases'
}
$one = @(Import-Csv -LiteralPath (Join-Path $First 'review.csv'))
$two = @(Import-Csv -LiteralPath (Join-Path $Second 'review.csv'))
if ($one.Count -ne $two.Count) { throw 'Different case counts' }
$summary = foreach ($row in $one) {
    $match = @($two | Where-Object { $_.caseId -ceq $row.caseId -and $_.callback -ceq $row.callback })
    if ($match.Count -ne 1 -or
        (Read-InitialRequest $First $row.caseId $left.model) -cne (Read-InitialRequest $Second $row.caseId $right.model)) {
        throw "Different initial input or callback for $($row.caseId)"
    }
    [pscustomobject]@{
        caseId = $row.caseId
        firstModel = $left.model
        secondModel = $right.model
        firstCalls = [int]$row.recordedRequests
        secondCalls = [int]$match[0].recordedRequests
        firstSeconds = ([timespan]$row.duration).TotalSeconds
        secondSeconds = ([timespan]$match[0].duration).TotalSeconds
    }
}
$summary
