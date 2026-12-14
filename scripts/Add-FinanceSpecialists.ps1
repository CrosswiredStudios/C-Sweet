#requires -Version 7.0
<#
.SYNOPSIS
Assemble the original Finance test fixtures outside the API's discovery directory.
The registered GitHub repositories own the released agents.
Existing source directories are preserved. Use -Refresh to archive older matching
source snapshots outside discovery and replace them. No installed package state is changed.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $Destination = (Join-Path $PSScriptRoot '../artifacts/finance-fixtures'),
    [switch] $Refresh
)

$ErrorActionPreference = 'Stop'
$source = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../agents/FinanceSpecialists'))
$root = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Destination))
$parent = Split-Path -Parent $root
function Move-CatalogSnapshot([string] $From, [string] $To) {
    # Windows indexing can hold a new source directory briefly. Never replace another writer's folder.
    for ($attempt = 0; ; $attempt++) {
        try { [IO.Directory]::Move($From, $To); return }
        catch [UnauthorizedAccessException], [IO.IOException] {
            if ($attempt -ge 5 -or (Test-Path -LiteralPath $To) -or !(Test-Path -LiteralPath $From)) { throw }
            Start-Sleep -Milliseconds (150 * ($attempt + 1))
        }
    }
}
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
    $existing = Test-Path -LiteralPath $target
    if ($existing) {
        if (!$Refresh) { Write-Verbose "Keeping $target"; continue }
        $current = Join-Path $target 'csweet-plugin.json'
        foreach ($path in @($target, $current)) {
            if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Refusing linked path $path"
            }
        }
        $old = Get-Content -LiteralPath $current -Raw | ConvertFrom-Json
        if ($old.id -cne $manifest.id -or $old.runtime.projectPath -cne $manifest.runtime.projectPath -or
            (Test-Path -LiteralPath (Join-Path $target '.git'))) { throw "Unexpected local source at $target" }
        if ([semver]$old.version -ge [semver]$manifest.version) { Write-Verbose "Keeping $target"; continue }
    }
    $action = if ($existing) { 'Archive older source and refresh Finance specialist' } else { 'Add Finance review specialist' }
    if (!$PSCmdlet.ShouldProcess($target, $action)) { continue }
    [void][IO.Directory]::CreateDirectory($root)
    $stage = Join-Path $parent ('.catalog-' + [guid]::NewGuid().ToString('N'))
    $runtime = Join-Path $stage 'src/FinanceSpecialist'
    [void][IO.Directory]::CreateDirectory($runtime)
    Copy-Item -LiteralPath $file -Destination $stage
    $asset = "finance-$($profile.Name)-v1.jpg"
    if ($manifest.catalog.imageUrl -cne "https://raw.githubusercontent.com/CrosswiredStudios/C-Sweet/main/src/CSweet.UI/wwwroot/images/agents/$asset") {
        throw "Unexpected portrait for $($manifest.id)"
    }
    $branding = Join-Path $stage 'assets/branding'
    [void][IO.Directory]::CreateDirectory($branding)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../src/CSweet.UI/wwwroot/images/agents/$asset") -Destination (Join-Path $branding 'portrait-v1.jpg')
    foreach ($name in @('README.md','Directory.Build.props','Directory.Packages.props')) {
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination $stage
    }
    foreach ($name in @('Program.cs','ReviewAgent.cs','FinanceSpecialist.csproj')) {
        Copy-Item -LiteralPath (Join-Path $source "src/FinanceSpecialist/$name") -Destination $runtime
    }
    if ((Split-Path -Parent $target) -ne $root -or (Split-Path -Parent $stage) -ne $parent) { throw 'Invalid catalog path.' }
    if ($existing) {
        $backup = Join-Path $parent ('.catalog-backup-' + $profile.Name + '-' + [guid]::NewGuid().ToString('N'))
        if ((Split-Path -Parent $backup) -ne $parent) { throw 'Invalid backup path.' }
        Move-CatalogSnapshot $target $backup
        "Previous source saved at $backup"
    }
    try { Move-CatalogSnapshot $stage $target }
    catch {
        if ($existing -and !(Test-Path -LiteralPath $target)) { Move-CatalogSnapshot $backup $target }
        throw
    }
    "Added $($manifest.id) $($manifest.version)"
}
