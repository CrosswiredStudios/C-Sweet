# Compare two isolated executions. The retained-state assertions run inside each
# callback. A recorded execution starts a separate business with new database IDs.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Live,
    [Parameter(Mandatory)][string]$Recorded
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Read-ReceiptFile([string]$Folder, [string]$FileName) {
    Get-Content -LiteralPath (Join-Path $Folder $FileName) -Raw -Encoding utf8 | ConvertFrom-Json -Depth 64
}

function Assert-CapturedCalls($Rows, $Run) {
    # Recheck the retained bytes after playback. Calls in the planning and
    # delivery streams each start at one. Both streams belong to the same case.
    $total = ($Rows | Measure-Object recordedRequests -Sum).Sum
    $files = @(Get-ChildItem -LiteralPath $Live -File)
    foreach ($suffix in 'request.json','response.json','binding.json','sha256') {
        if (@($files | Where-Object { $_.Name.EndsWith(".$suffix") }).Count -ne $total) {
            throw "Missing or unexpected $suffix capture"
        }
    }
    foreach ($row in $Rows) {
        $calls = @($files | Where-Object { $_.Name -clike "$($row.caseId)-*.binding.json" } |
            Sort-Object @{ Expression = { $_.Name.StartsWith("$($row.caseId)-delivery-") } }, Name)
        if ($calls.Count -ne $row.recordedRequests) { throw "Call count differs for $($row.caseId)" }
        $next = @{}
        $actors = foreach ($call in $calls) {
            $binding = Read-ReceiptFile $Live $call.Name
            $stream = $binding.scenario
            $next[$stream] = 1 + [int]$next[$stream]
            $prefix = '{0}-{1:D3}' -f $stream,$next[$stream]
            if ($stream -cnotin $row.caseId,"$($row.caseId)-delivery" -or
                $call.Name -cne "$prefix.binding.json" -or $binding.number -ne $next[$stream] -or
                $binding.route -cne "$($Run.route)/chat/completions") {
                throw "Out-of-sequence or unexpected capture $($call.Name)"
            }
            $request = Join-Path $Live "$prefix.request.json"
            $response = Join-Path $Live "$prefix.response.json"
            $digest = Get-Content -LiteralPath (Join-Path $Live "$prefix.sha256") -Raw
            if ((Get-FileHash -LiteralPath $request).Hash -ine $binding.digest -or
                (Get-FileHash -LiteralPath $response).Hash -ine $digest -or
                (Read-ReceiptFile $Live "$prefix.request.json").model -cne $Run.model) {
                throw "Changed provider capture $prefix"
            }
            $binding.actor
        }
        if (($actors -join ' > ') -cne $row.actors) { throw "Wrong actors for $($row.caseId)" }
    }
}

function Get-DeliveryTrace($Row) {
    # Compare the ordered actions and bind the worker's local task to its
    # completion. Lease and attempt UUIDs are local to a given business.
    $task = $null
    $revision = $null
    $reviewed = $false
    $leases = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $attempts = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $invalid = "Invalid delivery trace for $($Row.caseId)"
    foreach ($event in $Row.observations) {
        if ($event -cmatch '^Author (\S+) lease (\S+) stage \S+ task (\S+) target (.+)$') {
            if ($task -or !$Row.published.Count -or $Matches[3] -cnotin $Row.published.id -or !$leases.Add($Matches[2])) {
                throw "$invalid (missing published assignment or duplicate author lease)"
            }
            $task = $Matches[3]
            "author $($Matches[1]) $($Matches[4])"
        } elseif ($event -cmatch '^Delivered (\S+ revision (\S+) digest \S+) for attempt (\S+)$') {
            if (!$task -or $revision -or !$attempts.Add($Matches[3])) { throw "$invalid (author attempt)" }
            $revision = $Matches[2]
            "delivery $($Matches[1])"
        } elseif ($event -cmatch '^Quality (\S+) lease (\S+) attempt (\S+) verdict (.+)$') {
            if (!$revision -or $reviewed -or !$leases.Add($Matches[2]) -or !$attempts.Add($Matches[3])) {
                throw "$invalid (review lease or attempt)"
            }
            $reviewed = $true
            "review $($Matches[1]) $($Matches[4])"
        } elseif ($event -cmatch '^Replayed both completions for (\S+)\. (Current revision (\S+), versions \d+\.)$') {
            if (!$reviewed -or $task -cne $Matches[1] -or $revision -cne $Matches[3]) {
                throw "$invalid (completion requires the reviewed task and revision)"
            }
            $task = $null
            $revision = $null
            $reviewed = $false
            "replay $($Matches[2])"
        } elseif ($event -cmatch '^(Author |Delivered |Quality |Replayed both completions )') {
            throw "$invalid (unrecognized delivery event)"
        } else {
            $event
        }
    }
    if ($task) { throw "$invalid (missing completion for $task)" }
}

function Get-ObservedOutcome($Row) {
    if ($Row.result -cne 'Passed' -or $Row.recordedRequests -lt 1 -or
        $Row.repeatedContent.Count -or $Row.deliveries -ne $Row.replayedPairs -or
        $Row.deliveries -ne $Row.revisions.Count -or $Row.boardRedelivery -ceq 'changed' -or
        (($Row.published.Count -or $Row.deliveries) -and $Row.boardRedelivery -cne 'unchanged')) {
        throw "Incomplete or unsuccessful observations for $($Row.caseId) in $($Row.mode)"
    }
    [ordered]@{
        actors = $Row.actors
        requests = $Row.recordedRequests
        board = $Row.boardRedelivery
        assignments = @($Row.published | ForEach-Object { "$($_.plan)/$($_.assignment)" } | Sort-Object)
        versions = @($Row.revisions | Select-Object artifact,revision,digest)
        approvals = $Row.independentPasses
        redelivered = $Row.replayedPairs
        actions = @(Get-DeliveryTrace $Row)
    } | ConvertTo-Json -Compress -Depth 6
}

$manifest = Read-ReceiptFile $Live 'manifest.json'
$replay = Read-ReceiptFile $Recorded 'manifest.json'
if ($manifest.mode -cne 'live' -or $replay.mode -cne 'recorded' -or
    $manifest.model -cne $replay.model -or $manifest.route -cne $replay.route -or
    ($manifest.cases -join ',') -cne ($replay.cases -join ',') -or
    ($manifest.assemblies | ConvertTo-Json -Compress) -cne ($replay.assemblies | ConvertTo-Json -Compress)) {
    throw 'A replay must use the original build, case set, model and route.'
}
$original = @(& "$PSScriptRoot/Export-OrchestrationReceipts.ps1" -Run $Live -Verify)
$repeated = @(& "$PSScriptRoot/Export-OrchestrationReceipts.ps1" -Run $Recorded -Verify)
Assert-CapturedCalls $original $manifest
if (!$original.Count -or $original.Count -ne $manifest.cases.Count -or $original.Count -ne $repeated.Count -or
    @($original.caseId | Sort-Object -Unique).Count -ne $original.Count) {
    throw 'Missing or duplicate cases.'
}
foreach ($row in $original) {
    $pair = @($repeated | Where-Object { $_.caseId -ceq $row.caseId })
    if ($pair.Count -ne 1 -or $row.mode -cne 'live' -or $pair[0].mode -cne 'recorded' -or
        $row.model -cne $manifest.model -or $pair[0].model -cne $manifest.model -or
        (Get-ObservedOutcome $row) -cne (Get-ObservedOutcome $pair[0])) {
        throw "Replay differs for $($row.caseId)"
    }
}
Write-Output "$($manifest.model) · $($original.Count) matching recorded outcomes"
