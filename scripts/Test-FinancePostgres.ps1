#requires -Version 7.0
<#
.SYNOPSIS
Exercise Finance migrations and concurrent writes with a new disposable loopback database.
Uses a cached postgres:17-alpine image. No host directories or production data are mounted.
#>
[CmdletBinding()]
param([switch]$NoRestore,[switch]$NoBuild)

$ErrorActionPreference = 'Stop'
$original = $env:CSWEET_FINANCE_TEST_POSTGRES
$previousPassword = $env:POSTGRES_PASSWORD
$id = $null
try {
    $env:POSTGRES_PASSWORD = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
    $id = docker run --rm --pull never -d --publish 127.0.0.1::5432 --env POSTGRES_PASSWORD --env POSTGRES_DB=finance_validation postgres:17-alpine
    if ($LASTEXITCODE -or $id -notmatch '^[0-9a-f]{64}$') { throw 'Could not start the disposable PostgreSQL service.' }
    $address = docker port $id 5432/tcp
    if ($LASTEXITCODE -or $address -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Missing loopback binding.' }
    $port = $Matches[1]
    $env:CSWEET_FINANCE_TEST_POSTGRES = "Host=127.0.0.1;Port=$port;Database=finance_validation;Username=postgres;Password=$env:POSTGRES_PASSWORD"
    for ($attempt=0; $attempt -lt 60; $attempt++) {
        docker exec $id pg_isready -q -h 127.0.0.1 -U postgres -d finance_validation
        if (!$LASTEXITCODE) { break }
        Start-Sleep -Seconds 1
    }
    if ($LASTEXITCODE) { throw 'PostgreSQL did not become ready.' }
    $project = Join-Path $PSScriptRoot '../tests/CSweet.UnitTests/CSweet.UnitTests.csproj'
    $flags = @()
    if ($NoRestore) { $flags += '--no-restore' }
    if ($NoBuild) { $flags += '--no-build' }
    dotnet test $project -c Release --filter 'FullyQualifiedName~FinanceBooksUpgradeAndDeliverExactlyOnceWithCompetingWriters' @flags
    if ($LASTEXITCODE) { throw 'Finance PostgreSQL regression failed.' }
}
finally {
    $env:CSWEET_FINANCE_TEST_POSTGRES = $original
    $env:POSTGRES_PASSWORD = $previousPassword
    if ($id -match '^[0-9a-f]{64}$') {
        docker stop --time 5 $id | Out-Null
        if ($LASTEXITCODE) { Write-Warning "Check disposable finance test container $id." }
    }
}
