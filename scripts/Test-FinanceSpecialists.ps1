#requires -Version 7.0
<#
.SYNOPSIS
Build each Finance profile in a fresh directory and verify its package and runtime identity.
This does not run the catalog, change an installation or contact a model.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$stage = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('../artifacts/finance-build-' + [guid]::NewGuid().ToString('N'))))
& (Join-Path $PSScriptRoot 'Add-FinanceSpecialists.ps1') -Destination $stage
$profiles = @(Get-ChildItem -LiteralPath $stage -Directory)
if (!$profiles.Count) { throw 'No Finance profiles found.' }
$portraits = [Collections.Generic.HashSet[string]]::new()

function Read-FinancePackageEntry([IO.Compression.ZipArchive] $Package, [string] $Path) {
    $entry = $Package.GetEntry($Path)
    if (!$entry) { throw "Missing $Path" }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

foreach ($profile in $profiles) {
    $manifest = Get-Content -LiteralPath (Join-Path $profile.FullName 'csweet-plugin.json') -Raw | ConvertFrom-Json
    $id = $manifest.id
    $version = $manifest.version
    $project = Join-Path $profile.FullName 'src/FinanceSpecialist/FinanceSpecialist.csproj'
    if ($manifest.runtime.projectPath -cne 'src/FinanceSpecialist/FinanceSpecialist.csproj' -or
        $manifest.runtime.targetFramework -cne 'net10.0') { throw "Unexpected project for $id" }
    dotnet pack $project -c Release -o $stage "-p:PackageId=$id" -v quiet
    if ($LASTEXITCODE) { throw "Pack failed for $id" }
    $exe = Join-Path $profile.FullName 'src/FinanceSpecialist/bin/Release/net10.0/FinanceSpecialist.dll'
    dotnet $exe --self-test
    if ($LASTEXITCODE) { throw "Manifest self-test failed for $id" }
    $package = [IO.Compression.ZipFile]::OpenRead((Join-Path $stage "$id.$version.nupkg"))
    try {
        $spec = [xml](Read-FinancePackageEntry $package "$id.nuspec")
        $payload = Read-FinancePackageEntry $package 'contentFiles/any/net10.0/csweet-plugin.json' | ConvertFrom-Json
        $portrait = $package.GetEntry('contentFiles/any/net10.0/assets/branding/portrait-v1.jpg')
        if (!$portrait -or !$portrait.Length -or $payload.catalog.imageUrl -cne $manifest.catalog.imageUrl) {
            throw "Missing artwork for $id"
        }
        $stream = $portrait.Open()
        try { $digest = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
        $asset = ([uri]$payload.catalog.imageUrl).Segments[-1]
        if (!$portraits.Add($digest) -or $digest -cne (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot "../src/CSweet.UI/wwwroot/images/agents/$asset")).Hash) {
            throw "Duplicate or mismatched portrait for $id"
        }
        if ($spec.package.metadata.version -cne $version -or $spec.package.metadata.id -cne $id -or
            $payload.version -cne $version -or $payload.id -cne $id -or
            !$package.GetEntry('lib/net10.0/FinanceSpecialist.dll')) { throw "Package mismatch for $id $version" }
    } finally { $package.Dispose() }
    "Verified $id $version"
}
"Packages in $stage"
