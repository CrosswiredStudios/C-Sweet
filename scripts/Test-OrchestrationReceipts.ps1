# Offline unit fixtures for the comparison tool. These have no delivery credit.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$parent = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath
$name = 'receipt-unit-' + [guid]::NewGuid().ToString('N')
$fixtures = Join-Path $parent $name
$null = New-Item -ItemType Directory -Path $fixtures
try {
$source = Join-Path $fixtures 'live'
$playback = Join-Path $fixtures 'recorded'
function New-ReceiptFixture([string]$Directory,[string]$Model,[string]$Subject,[string]$Trace = '') {
  foreach ($mode in 'live','recorded') {
    $path = New-Item -ItemType Directory -Path (Join-Path $Directory $mode)
    @{
        mode=$mode; model=$Model; route='https://fixture.invalid/v1'
        cases=@('Sample'); assemblies=@(@{name='fixture';digest='sample'})
    } | ConvertTo-Json -Depth 5 | Set-Content "$path/manifest.json"
    [pscustomobject]@{
        caseId='sample'; callback='Sample'; mode=$mode; result='Passed'
        model=$Model; actors='reader'; duration='00:00:01'
        initialInput='present'; recordedRequests=1
    } | Export-Csv "$path/review.csv"
    ('<TestRun><Results><UnitTestResult testName="Offline.Sample" duration="00:00:01" outcome="Passed"><Output><StdOut>' +
        [Security.SecurityElement]::Escape($Trace) +
        '</StdOut></Output></UnitTestResult></Results><ResultSummary outcome="Completed" /></TestRun>') |
        Set-Content "$path/results.trx"
    if ($mode -eq 'live') {
        [ordered]@{model=$Model; messages=@(@{content=$Subject})} | ConvertTo-Json -Depth 5 | Set-Content "$path/sample-001.request.json"
        @{model=$Model; text='synthetic fixture'} | ConvertTo-Json | Set-Content "$path/sample-001.response.json"
        (Get-FileHash "$path/sample-001.response.json").Hash | Set-Content "$path/sample-001.sha256" -NoNewline
        @{
            scenario='sample'; number=1; actor='reader'; route='https://fixture.invalid/v1/chat/completions'
            digest=(Get-FileHash "$path/sample-001.request.json").Hash
        } | ConvertTo-Json | Set-Content "$path/sample-001.binding.json"
    }
    & "$PSScriptRoot/Export-OrchestrationReceipts.ps1" -Run $path -OutputFile "$path/effects.json"
  }
}

New-ReceiptFixture $fixtures unit-fixture 'Verify May'
foreach ($subject in 'Verify May','Verify June') {
    $other = New-Item -ItemType Directory -Path (Join-Path $fixtures $subject)
    New-ReceiptFixture $other second-fixture $subject
    try {
        $pair = @(& "$PSScriptRoot/Compare-OrchestrationJourneys.ps1" -First $source -FirstReplay $playback `
            -Second "$other/live" -SecondReplay "$other/recorded")
    } catch {
        if ($subject -ne 'Verify June' -or !$_.Exception.Message.StartsWith('Different initial input')) { throw }
        Write-Output 'Rejected changed subject despite two internally consistent replays'
        continue
    }
    if ($subject -ne 'Verify May' -or $pair.Count -ne 1 -or $pair[0].caseId -cne 'sample') { throw 'Unexpected paired results' }
}

$compare = Join-Path $PSScriptRoot 'Compare-OrchestrationReceipts.ps1'
& $compare -Live $source -Recorded $playback
$checks = [ordered]@{
    outcome='Inconsistent test result'
    callback='Incomplete callback inventory'
    request='Changed provider capture'
    response='Changed provider capture'
    route='Out-of-sequence or unexpected capture'
    duplicate='Missing or unexpected'
    summary='The exported observations differ'
}
foreach ($fault in $checks.Keys) {
    $trial = New-Item -ItemType Directory -Path (Join-Path $fixtures $fault)
    Copy-Item -LiteralPath $source,$playback -Destination $trial -Recurse
    $live = Join-Path $trial 'live'
    $replay = Join-Path $trial 'recorded'
    switch ($fault) {
        outcome { (Get-Content "$replay/results.trx" -Raw).Replace('Passed','Failed') | Set-Content "$replay/results.trx" }
        callback { (Get-Content "$replay/review.csv" -Raw).Replace('Sample','Other') | Set-Content "$replay/review.csv" }
        request { Add-Content "$live/sample-001.request.json" -Value ' ' -NoNewline }
        response { Add-Content "$live/sample-001.response.json" -Value ' ' -NoNewline }
        route { (Get-Content "$live/sample-001.binding.json" -Raw).Replace('/v1/','/v2/') | Set-Content "$live/sample-001.binding.json" }
        duplicate { Copy-Item "$live/sample-001.response.json" "$live/sample-002.response.json" }
        summary { (Get-Content "$replay/effects.json" -Raw).Replace('reader','other') | Set-Content "$replay/effects.json" }
    }
    try {
        & $compare -Live $live -Recorded $replay
    } catch {
        if (!$_.Exception.Message.StartsWith($checks[$fault])) { throw }
        Write-Output "Rejected $fault"
        continue
    }
    throw "Accepted $fault in $trial"
}
# Give both sides the same trace. Agreement cannot compensate for a missing
# review, a reused lease or replay of the wrong revision.
$trace = @'
Before redelivery {"items":[{"id":"task-a","proposalItemKey":"item-a","planningRevision":1,"assignmentRevision":1,"proposalCoordinationSessionId":"session"}]}
After redelivery {"items":[{"id":"task-a","proposalItemKey":"item-a","planningRevision":1,"assignmentRevision":1,"proposalCoordinationSessionId":"session"}]}
Author contributor lease writer stage author-stage task task-a target submission
Delivered document revision rev-a digest observed for attempt authored
Quality verifier lease reader attempt checked verdict passed Reviewed the candidate.
Replayed both completions for task-a. Current revision rev-a, versions 1.
'@
$review = ($trace -split '\r?\n')[4]
$examples = [ordered]@{
    complete = $trace
    omitted = $trace.Replace($review,'')
    wrongRevision = $trace.Replace('Current revision rev-a','Current revision rev-b')
    sameLease = $trace.Replace('lease reader','lease writer')
    sameAttempt = $trace.Replace('attempt checked','attempt authored')
    doubleReview = $trace.Replace($review,"$review`n$review")
}
foreach ($example in $examples.GetEnumerator()) {
    $trial = Join-Path $fixtures $example.Key
    New-ReceiptFixture $trial unit-fixture 'Check the revision' $example.Value
    try {
        & $compare -Live "$trial/live" -Recorded "$trial/recorded"
    } catch {
        if ($example.Key -eq 'complete' -or !$_.Exception.Message.StartsWith('Invalid delivery trace')) { throw }
        Write-Output "Rejected $($example.Key)"
        continue
    }
    if ($example.Key -ne 'complete') { throw "Accepted $($example.Key) in both traces" }
}
} finally {
    $directory = Get-Item -LiteralPath $fixtures
    if ($directory.Parent.FullName -ine $parent.TrimEnd('\','/') -or $directory.Name -cne $name -or
        $directory.FullName -ine (Join-Path $parent $name) -or
        ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $fixtures -Force -Recurse -Attributes ReparsePoint)) {
        throw "Unexpected fixture directory. Retained $fixtures"
    }
    Remove-Item -LiteralPath $directory.FullName -Recurse -Force
}
