# Cross the process boundary using only the serialized register and pinned NuGet packages.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Results,
    [Parameter(Mandatory)][string]$NuGetConfig,
    [Parameter(Mandatory)][string]$CandidateConfig,
    [Parameter(Mandatory)][string]$PreviousFeed,
    [Parameter(Mandatory)][string]$CandidateFeed,
    [string]$Previous = '5.83.0',
    [string]$Candidate = '5.85.0'
)
$ErrorActionPreference = 'Stop'
$root = (New-Item -ItemType Directory -Path $Results).FullName
foreach ($version in $Previous,$Candidate) {
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use exact release versions.' }
    $dir = (New-Item -ItemType Directory -Path "$root/$version").FullName
    $symbol = if ($version -eq $Candidate) { 'CURRENT' }
        elseif ([version]$version -ge [version]'5.84.0') { 'SPLIT_READER' }
        else { 'LEGACY' }
    $settings = if ($symbol -eq 'CURRENT') { $CandidateConfig } else { $NuGetConfig }
    $feed = if ($symbol -eq 'CURRENT') { $CandidateFeed } else { $PreviousFeed }
    $config = (Resolve-Path -LiteralPath $settings).Path
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <DefineConstants>$symbol</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="CSweet.Agent.SDK" Version="[$version]" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath "$dir/Reader.csproj"
    Copy-Item "$PSScriptRoot/OrchestrationReader.cs" "$dir/Program.cs"
    & dotnet build "$dir/Reader.csproj" -c Release "-p:RestoreConfigFile=$config" "-p:RestorePackagesPath=$root/packages" `
        -p:ManagePackageVersionsCentrally=false -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false
    if ($LASTEXITCODE) { throw "Could not build reader $version" }
    $package = "$root/packages/csweet.agent.sdk/$version/csweet.agent.sdk.$version.nupkg"
    if ((Get-FileHash -LiteralPath $package).Hash -ne
        (Get-FileHash -LiteralPath "$feed/CSweet.Agent.SDK.$version.nupkg").Hash) {
        throw "The restored SDK $version differs from the selected package."
    }
}
foreach ($step in 'seed','upgrade','rollback') {
    $version = if ($step -eq 'upgrade') { $Candidate } else { $Previous }
    & dotnet "$root/$version/bin/Release/net10.0/Reader.dll" $step $root
    if ($LASTEXITCODE) { throw "Register compatibility check failed at $step" }
}
