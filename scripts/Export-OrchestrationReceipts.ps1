# Run against a private synthetic results directory. Derive observations only.
# Missing observations stay missing, even when the test itself passed.
[CmdletBinding(DefaultParameterSetName='Export')]
param(
    [Parameter(Mandatory)][string]$Run,
    [Parameter(Mandatory,ParameterSetName='Export')][string]$OutputFile,
    [Parameter(Mandatory,ParameterSetName='Verify')][switch]$Verify
)
# Optional TRX output and provider usage may be absent on a failed or brokered call.
Set-StrictMode -Off
$ErrorActionPreference = 'Stop'
if (!$Verify -and (Test-Path -LiteralPath $OutputFile)) { throw 'Select a new file to preserve previous observations.' }
$report = [xml](Get-Content -LiteralPath (Join-Path $Run 'results.trx') -Raw -Encoding UTF8)
$rows = @(Import-Csv -LiteralPath (Join-Path $Run 'review.csv'))
if ($Verify) {
    $manifest = Get-Content -LiteralPath (Join-Path $Run 'manifest.json') -Raw | ConvertFrom-Json
    $tests = @($report.TestRun.Results.UnitTestResult)
    if (!$rows.Count -or $tests.Count -ne $rows.Count -or
        $report.TestRun.ResultSummary.outcome -cne 'Completed' -or
        @($rows.caseId | Sort-Object -Unique).Count -ne $rows.Count -or
        @($rows.callback | Sort-Object -Unique).Count -ne $rows.Count -or
        ($rows.callback -join ',') -cne ($manifest.cases -join ',')) {
        throw "Incomplete callback inventory in $Run"
    }
}
$observations = foreach ($row in $rows) {
    $cases = @($report.TestRun.Results.UnitTestResult | Where-Object { $_.testName.EndsWith("." + $row.callback) })
    if ($cases.Count -gt 1) { throw "Ambiguous callback $($row.callback)" }
    if ($Verify -and ($cases.Count -ne 1 -or $cases[0].outcome -cne 'Passed' -or
        $row.result -cne $cases[0].outcome -or $row.duration -cne $cases[0].duration -or
        $row.mode -cne $manifest.mode -or $row.model -cne $manifest.model -or
        $row.initialInput -cnotin 'present','identical' -or $row.caseId -cnotmatch '^[a-zA-Z0-9_-]+$')) {
        throw "Inconsistent test result for $($row.callback) in $Run"
    }
    $lines = [string]$cases[0].Output.StdOut -split '\r?\n'
    $before = @($lines -cmatch '^Before redelivery ')
    $after = @($lines -cmatch '^After redelivery ')
    $state = 'unobserved'
    $links = @()
    if ($before.Count -eq 1 -and $after.Count -eq 1) {
        $saved = $before[0].Substring('Before redelivery '.Length)
        $state = if ($saved -ceq $after[0].Substring('After redelivery '.Length)) { 'unchanged' } else { 'changed' }
        $links = @((ConvertFrom-Json $saved -Depth 60).items | Where-Object proposalItemKey |
            ForEach-Object { [ordered]@{
                id = $_.id
                proposal = $_.proposalItemKey
                plan = $_.planningRevision
                assignment = $_.assignmentRevision
                session = $_.proposalCoordinationSessionId
            } })
    }
    $events = @($lines | Where-Object {
        $_ -cmatch '^(Author \S+ lease |Delivered \S+ revision |Quality \S+ lease |Replayed both completions |Personal answer on host |Sprint \d+ active,)'
    })
    $versions = @($events | ForEach-Object {
        if ($_ -cmatch '^Delivered (\S+) revision (\S+) digest (\S+) for attempt (\S+)$') {
            [pscustomobject]@{ artifact=$Matches[1]; revision=$Matches[2]; digest=$Matches[3]; attempt=$Matches[4] }
        }
    })
    if ($versions.Count -ne @($events -cmatch '^Delivered ').Count) {
        throw "Missing revision details for $($row.caseId)"
    }
    # An idempotent replay of one revision differs from two writes of the same
    # content. Different independently approved artifacts can have identical bytes.
    $repeated = @($versions | Group-Object artifact,digest | Where-Object {
        @($_.Group.revision | Select-Object -Unique).Count -gt 1
    } | ForEach-Object { $_.Group })
    $usage = $null
    if ($row.mode -eq 'live') {
        $turns = @(Get-ChildItem -LiteralPath $Run -Filter "$($row.caseId)-*.response.json" | ForEach-Object {
            $response = Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($response.model -cne $row.model) { throw "Unexpected provider model in $($_.Name)" }
            [pscustomobject]@{
                inputTokens = $response.usage.prompt_tokens
                outputTokens = $response.usage.completion_tokens
            }
        })
        $counted = @($turns | Where-Object { $null -ne $_.inputTokens -and $null -ne $_.outputTokens })
        $usage = [ordered]@{
            observed = $counted.Count
            missing = [int]$row.recordedRequests - $counted.Count
            inputTokens = ($counted | Measure-Object inputTokens -Sum).Sum
            outputTokens = ($counted | Measure-Object outputTokens -Sum).Sum
        }
    }
    [ordered]@{
        caseId = $row.caseId
        mode = $row.mode
        result = $row.result
        duration = $row.duration
        model = $row.model
        actors = $row.actors
        recordedRequests = [int]$row.recordedRequests
        usage = $usage
        boardRedelivery = $state
        published = $links
        deliveries = @($events -cmatch '^Delivered ').Count
        repeatedContent = $repeated
        revisions = $versions
        independentPasses = @($events -cmatch '^Quality \S+ lease \S+ attempt \S+ verdict passed ').Count
        replayedPairs = @($events -cmatch '^Replayed both completions ').Count
        observations = $events
        failure = [string]$cases[0].Output.ErrorInfo.Message
    }
}
$json = ConvertTo-Json -InputObject @($observations) -Depth 8
if ($Verify) {
    $saved = Get-Content -LiteralPath (Join-Path $Run 'effects.json') -Raw -Encoding utf8
    if (($saved.Trim() -replace '\r\n',"`n") -cne ($json -replace '\r\n',"`n")) {
        throw "The exported observations differ from the original results in $Run"
    }
    return ($json | ConvertFrom-Json -Depth 64)
}
$json | Out-File -LiteralPath $OutputFile -NoClobber -Encoding utf8
