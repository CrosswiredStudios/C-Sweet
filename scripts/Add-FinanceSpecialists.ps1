#requires -Version 7.0
<#
.SYNOPSIS
Assemble each Finance specialist as an independent source for catalog discovery.
Existing source directories are preserved. No installed package state is changed.
#>
[CmdletBinding(SupportsShouldProcess)]
param([string] $Destination = (Join-Path $PSScriptRoot '../src/CSweet.Api/Plugins/Agents'))

$ErrorActionPreference = 'Stop'
$source = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../agents/FinanceSpecialists'))
$root = [IO.Path]::GetFullPath($Destination)
$parent = Split-Path -Parent $root
foreach ($directory in @($parent, $root)) {
    if ((Test-Path -LiteralPath $directory) -and ((Get-Item -LiteralPath $directory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing linked path $directory"
    }
}
foreach ($profile in Get-ChildItem -LiteralPath (Join-Path $source 'profiles') -Directory) {
    $file = Join-Path $profile.FullName 'csweet-plugin.json'
    $manifest = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if ($profile.Name -notmatch '^[a-z-]+$' -or $manifest.id -cne ('com.csweet.finance.' + $profile.Name)) { throw 'Invalid Finance profile.' }
    $target = Join-Path $root ('CSweet.Agent.Finance.' + $profile.Name)
    if (Test-Path -LiteralPath $target) { Write-Verbose "Keeping $target"; continue }
    if (!$PSCmdlet.ShouldProcess($target, 'Add Finance review specialist')) { continue }
    [void][IO.Directory]::CreateDirectory($root)
    $stage = Join-Path $parent ('.catalog-' + [guid]::NewGuid().ToString('N'))
    $runtime = Join-Path $stage 'src/FinanceSpecialist'
    [void][IO.Directory]::CreateDirectory($runtime)
    Copy-Item -LiteralPath $file -Destination $stage
    foreach ($name in @('README.md','Directory.Build.props','Directory.Packages.props')) {
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination $stage
    }
    foreach ($name in @('Program.cs','ReviewAgent.cs','FinanceSpecialist.csproj')) {
        Copy-Item -LiteralPath (Join-Path $source "src/FinanceSpecialist/$name") -Destination $runtime
    }
    if ((Split-Path -Parent $target) -ne $root -or (Split-Path -Parent $stage) -ne $parent) { throw 'Invalid catalog path.' }
    [IO.Directory]::Move($stage,$target)
    "Added $($manifest.id) $($manifest.version)"
}
