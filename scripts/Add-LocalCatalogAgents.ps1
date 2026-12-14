#requires -Version 7.0
<#
.SYNOPSIS
Copies missing first-party source trees into the Development API's local agent catalog.
.DESCRIPTION
Repository roots are trusted checkout parents. Existing directories and local edits
are preserved. No agent code is built, installed or run.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string[]] $RepositoryRoot = @((Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
)

$ErrorActionPreference = 'Stop'
$api = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../src/CSweet.Api'))
$catalog = (Get-Content -LiteralPath (Join-Path $api 'first-party-agents.json') -Raw | ConvertFrom-Json).CSweet.Marketplace.FirstPartyAgents
$plugins = Join-Path $api 'Plugins'
$destination = Join-Path $plugins 'Agents'
$roots = @($RepositoryRoot | ForEach-Object { (Get-Item -LiteralPath $_).FullName })

function Assert-CatalogPath([string] $Root, [string] $Relative) {
    $current = $Root
    foreach ($part in ($Relative -split '[/\\]')) {
        if ($part -in '', '.', '..' -or $part.Contains(':')) { throw "Invalid path $Relative" }
        $current = Join-Path $current $part
        if ([IO.Path]::GetFullPath($current) -ne $current) { throw "Noncanonical path $current" }
        if ((Test-Path -LiteralPath $current) -and
            ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing linked path $current"
        }
    }
}

Assert-CatalogPath $api 'Plugins/Agents'
$present = @{}
if (Test-Path -LiteralPath $destination) {
    foreach ($dir in Get-ChildItem -LiteralPath $destination -Directory) {
        Assert-CatalogPath $destination "$($dir.Name)/csweet-plugin.json"
        $file = Join-Path $dir.FullName 'csweet-plugin.json'
        if (Test-Path -LiteralPath $file) {
            $existing = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
            if ($existing.kind -eq 'agent') { $present[$existing.id] = $existing.version }
        }
    }
}

foreach ($entry in $catalog) {
    if ($entry.RepositoryUrl -notmatch '^https://github\.com/CrosswiredStudios/(CSweet\.Agent\.[a-zA-Z0-9.-]+)$') {
        throw "Unexpected catalog repository for $($entry.AgentId)"
    }
    $name = $Matches[1]
    $matchesAt = @($roots | Where-Object { Test-Path -LiteralPath (Join-Path $_ $name) -PathType Container })
    if ($matchesAt.Count -eq 0) {
        if (!$present.ContainsKey($entry.AgentId)) { Write-Warning "Missing checkout $name" }
        continue
    }
    if ($matchesAt.Count -ne 1) { throw "Multiple source checkouts for $name" }
    Assert-CatalogPath $matchesAt[0] "$name/csweet-plugin.json"
    $source = Join-Path $matchesAt[0] $name
    $manifest = Get-Content -LiteralPath (Join-Path $source 'csweet-plugin.json') -Raw | ConvertFrom-Json
    if ($manifest.kind -ne 'agent' -or $manifest.id -cne $entry.AgentId) { throw "Wrong manifest in $source" }
    if ($present.ContainsKey($manifest.id)) {
        $localVersion = $present[$manifest.id]
        if ($localVersion -ne $manifest.version) { Write-Warning "Keeping $name $localVersion (checkout $($manifest.version))" }
        continue
    }

    $target = Join-Path $destination $name
    if (Test-Path -LiteralPath $target) { throw "Local directory already occupied at $target" }
    if (!$PSCmdlet.ShouldProcess($target, "Add local source $($manifest.version)")) { continue }

    # Include current runtime sources, embedded resources and build inputs only.
    # Git ignores and the file allowlist keep logs, secrets and build outputs outside the archive.
    $paths = git -C $source ls-files --cached --others --exclude-standard -- src extensions profiles assets/branding "docs/coverage-????.md" csweet-plugin.json README.md GRANTS.md LICENSE LICENSE.md Directory.Build.props Directory.Build.targets Directory.Packages.props
    if ($LASTEXITCODE) { throw "Cannot enumerate checkout $source" }
    $files = @($paths | Where-Object {
        $_ -notmatch '(^|/)(\.|bin/|obj/|artifacts/|node_modules/|TestResults/)' -and
        ($_ -match '^(csweet-plugin\.json|Directory\.(Build\.(props|targets)|Packages\.props)|README\.md|GRANTS\.md|LICENSE(\.md)?|docs/coverage-[0-9]{4}\.md)$' -or
         $_ -match '^src/.+\.(cs|csproj|props|targets|mjs|cjs|py|html|in|lock)$' -or
         $_ -match '^src/CSweet\.Agent\.Finance\.TaxPrep/(Rules/[0-9]{4}\.json|(FederalTable|CaliforniaTable|EarnedCredit)[0-9]{4}\.csv)$' -or
         $_ -match '^src/[^/]+/(Authorities|Sources[0-9]+|appsettings)\.json$' -or
         $_ -match '^(profiles|extensions)/.+\.(cs|json)$' -or
         $_ -match '^assets/branding/[^/]+\.(png|jpg|svg)$')
    })
    if ('csweet-plugin.json' -notin $files -or ($manifest.runtime.projectPath -replace '\\','/') -notin $files) {
        throw "Missing manifest or runtime project in $name"
    }
    if ($files -like '*/appsettings.json') {
        $changed = git -C $source status --porcelain -- 'src/*/appsettings.json'
        if ($LASTEXITCODE -or $changed) { throw "Review local appsettings changes in $name before copying." }
    }
    # Publish a complete directory to discovery in one same-volume rename.
    $stage = Join-Path $plugins ('.catalog-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($destination)
    foreach ($relative in $files) {
        Assert-CatalogPath $source $relative
        $out = Join-Path $stage $relative
        [void][IO.Directory]::CreateDirectory((Split-Path $out -Parent))
        [IO.File]::Copy((Join-Path $source $relative), $out, $false)
    }
    Assert-CatalogPath $api "Plugins/Agents/$name"
    Assert-CatalogPath $api "Plugins/$(Split-Path $stage -Leaf)"
    [IO.Directory]::Move($stage, $target)
    $present[$manifest.id] = $manifest.version
    "Added $name $($manifest.version)"
}
