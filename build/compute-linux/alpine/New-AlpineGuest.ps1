[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $OutputPath,
    [scriptblock] $ReportProgress = { param($phase, $message) Write-Host $message },
    [switch] $BaseOnly
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$destination = [IO.Path]::GetFullPath($OutputPath)
if ([IO.File]::Exists($destination) -or [IO.File]::Exists("$destination.build.json")) { throw 'The output image already exists.' }
$parent = [IO.Path]::GetDirectoryName($destination)
[IO.Directory]::CreateDirectory($parent) | Out-Null
$stage = Join-Path $parent ('.alpine-build-' + [guid]::NewGuid().ToString('N'))
$guest = Join-Path $stage 'guest'
$workloads = Join-Path $stage 'workloads'
$output = Join-Path $stage 'output'
foreach ($dir in $guest,$workloads,$output) { [IO.Directory]::CreateDirectory($dir) | Out-Null }
function Invoke-Docker([string[]] $Arguments) {
    & docker @Arguments | Out-Host
    if ($LASTEXITCODE) { throw "Docker $($Arguments[0]) failed with exit code $LASTEXITCODE." }
}
try {
    & $ReportProgress 'build-guest' 'Publishing the Alpine compute service.'
    dotnet publish (Join-Path $root 'src/CSweet.Compute.Guest/CSweet.Compute.Guest.csproj') -c Release -r linux-musl-x64 --self-contained true -p:InvariantGlobalization=true -o $guest | Out-Host
    if ($LASTEXITCODE) { throw 'The Alpine guest publish failed.' }
    if (!$BaseOnly) {
        & $ReportProgress 'build-guest' 'Preparing offline Node, Python and browser images.'
        $images = @{
            'csweet/python:3.12' = 'python@sha256:2fe5997d249a808b8eeea52c58a1dbffbba28754dc11699ef5c029f2d818ce79'
            'csweet/node:22' = 'node@sha256:4d676821dff059fd00d277ee4261ef34ea712317fed0737c03941481b5760c96'
        }
        foreach ($name in $images.Keys) {
            Invoke-Docker @('pull','--platform','linux/amd64',$images[$name])
            Invoke-Docker @('tag',$images[$name],$name)
        }
        Invoke-Docker @('build','--platform','linux/amd64','-t','csweet/browser-tests:1.64.0',(Join-Path $PSScriptRoot '../browser'))
        Invoke-Docker @('save','-o',(Join-Path $workloads 'workloads.tar'),'csweet/node:22','csweet/python:3.12','csweet/browser-tests:1.64.0')
    }
    & $ReportProgress 'build-guest' 'Assembling the Alpine Hyper-V disk with its signed UEFI boot chain.'
    Invoke-Docker @('buildx','build','--platform','linux/amd64','--build-context',"guest=$guest",'--build-context',"workloads=$workloads",'--output',"type=local,dest=$output",$PSScriptRoot)
    $built = Join-Path $output 'alpine-compute.vhdx'
    $digest = (Get-FileHash -LiteralPath $built -Algorithm SHA256).Hash.ToLowerInvariant()
    $metadata = @{ ImagePath=$destination; Sha256=$digest; Distribution='alpine'; Architecture='x64'; IncludesWorkloads=!$BaseOnly }
    $metadata | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'build.json') -Encoding utf8
    [IO.File]::Move($built, $destination)
    [IO.File]::Move((Join-Path $output 'build.json'), "$destination.build.json")
    Write-Output $destination
} finally {
    $resolved = [IO.Path]::GetFullPath($stage)
    if ([IO.Path]::GetDirectoryName($resolved) -eq $parent -and [IO.Path]::GetFileName($resolved) -match '^\.alpine-build-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
