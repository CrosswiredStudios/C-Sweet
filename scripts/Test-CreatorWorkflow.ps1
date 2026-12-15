[CmdletBinding()]
param(
    [string] $RepositoriesRoot = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string] $OutputPath,
    [string] $RestoreSource
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $RepositoriesRoot).Path
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'tests/CSweet.CreatorWorkflow.Tests/CSweet.CreatorWorkflow.Tests.csproj'
foreach ($name in @('CSweet.Agent.Content.SeriesProducer', 'CSweet.Agent.Content.EditorialReviewer',
        'CSweet.Agent.GenerativeArtist.ComfyUI', 'CSweet.Plugins.Toolchain.MediaProduction', 'CSweet.Plugins.Platform.TikTok')) {
    if (!(Test-Path -LiteralPath (Join-Path $root "$name/csweet-plugin.json"))) { throw "Missing $name in $root" }
}
if (!(Test-Path -LiteralPath (Join-Path $root 'CSweet.Plugins.CreatorStudio/CreatorStudio.csdt'))) {
    throw 'Creator Studio document plug-in is missing.'
}
foreach ($tool in @('dotnet', 'ffmpeg', 'ffprobe')) { Get-Command -Name $tool -CommandType Application -ErrorAction Stop | Out-Null }
if (!$OutputPath) {
    $OutputPath = Join-Path $repo ('artifacts/creator-workflow/' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
}
$destination = [System.IO.Path]::GetFullPath($OutputPath)
if ((Test-Path -LiteralPath $destination) -and (Get-ChildItem -LiteralPath $destination -Force)) {
    throw "Use an empty output directory. Existing files were preserved in $destination."
}
$previous = $env:CSWEET_CREATOR_EXPORTS
try {
    $env:CSWEET_CREATOR_EXPORTS = $destination
    $options = @('-c','Release','-m:1',"-p:CSweetCreatorRepositoriesRoot=$root",'-p:UseLocalCSweetAgentSdk=false',
        '-p:UseLocalCSweetWorkManagementContracts=false','--filter','Category=AgentHarness&FullyQualifiedName!~Live_team_from_original_pitch_to_private_channel_previews',
        '--logger','console;verbosity=normal','-v:q')
    if ($RestoreSource) {
        $options += "-p:RestoreSources=$RestoreSource"
        $options += '-p:NuGetAudit=false'
    }
    dotnet test $project @options
    if ($LASTEXITCODE) { throw 'Creator workflow tests failed.' }
    foreach ($path in @($destination,(Join-Path $destination 'kai'))) {
        foreach ($platform in @('youtube','tiktok')) {
            $video = Join-Path $path "$platform.mp4"
            $digest = (Get-FileHash -LiteralPath $video -Algorithm SHA256).Hash.ToLowerInvariant()
            $checklist = Get-Content -LiteralPath (Join-Path $path "$platform.md") -Raw
            if (!$checklist.Contains("SHA-256 $digest")) { throw "Checklist mismatch for $video" }
            $json = ffprobe -v error -show_entries stream=codec_name,width,height,duration,nb_frames -of json $video
            if ($LASTEXITCODE) { throw "Cannot inspect $video" }
            $tracks = @((($json -join "`n") | ConvertFrom-Json).streams)
            if ($tracks.Count -ne 1 -or $tracks[0].codec_name -ne 'h264' -or $tracks[0].width -ne 1080 -or
                $tracks[0].height -ne 1920 -or [int]$tracks[0].nb_frames -ne 720 -or [double]$tracks[0].duration -ne 24) {
                throw "Unexpected video format for $video"
            }
            Write-Output "Verified $video · 1080x1920 · 24 seconds · SHA-256 $digest"
        }
    }
}
finally {
    $env:CSWEET_CREATOR_EXPORTS = $previous
}
