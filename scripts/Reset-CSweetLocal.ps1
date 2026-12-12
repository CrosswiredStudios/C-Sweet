#Requires -Version 5.1
<#
.SYNOPSIS
Previews or applies a destructive reset of the default Windows development installation.
.DESCRIPTION
Close AppHost, C-Sweet, builds and setup first. Run in elevated Windows PowerShell 5.1 or later as the
development user. Preview is the default; -Apply is required for any mutation.
This resets ALL local C-Sweet businesses, including ones still present in the DB.
Registered Office and Compute storage are included. Other custom storage, remote offices, Compose, certificates and shared SDK caches are excluded.
See docs/implementation/local-reset.md for scope and recovery instructions.
.PARAMETER KeepOfficePayload
Keep the downloaded Office release archives for reuse when installing on the same drive.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [switch] $Apply,
    [switch] $IncludeBuildOutputs,
    [switch] $IncludeUserData,
    [switch] $ResetDatabase,
    [switch] $All,
    [string] $RepositoryRoot,
    [switch] $KeepOfficePayload
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-CSweetResetAbsolutePath([string] $Path) {
    # .NET Framework lacks Path.IsPathFullyQualified. IsPathRooted alone would
    # incorrectly accept C:relative and \current-drive-relative paths.
    # Accept ordinary drive/UNC paths; refuse device namespaces for deletion.
    $normalized = $Path.Replace('/', '\')
    return $normalized -match '^[A-Za-z]:\\' -or
        $normalized -match '^\\\\(?![?.]\\)[^\\]+\\[^\\]+(?:\\|$)'
}

function Test-CSweetResetWithin([string] $Path, [string] $Root) {
    if (-not (Test-CSweetResetAbsolutePath $Path) -or -not (Test-CSweetResetAbsolutePath $Root)) { return $false }
    try {
        $candidate = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
        $boundary = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    } catch { return $false }
    return $candidate.Equals($boundary, [StringComparison]::OrdinalIgnoreCase) -or
        $candidate.StartsWith($boundary + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)
}

function Assert-CSweetResetPath([string] $Path, [string] $Boundary) {
    if (-not (Test-CSweetResetWithin $Path $Boundary) -or
        [IO.Path]::GetFullPath($Path).TrimEnd('\') -eq [IO.Path]::GetPathRoot($Path).TrimEnd('\')) {
        throw "Unsafe reset path: $Path (boundary: $Boundary)"
    }
    # Check ancestors too: a safe-looking child of a junction is not a safe target.
    $current = [IO.Path]::GetFullPath($Path)
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Reset refuses linked paths: $current"
            }
        }
        $current = Split-Path -Parent $current
    }
}

function Test-CSweetResetBuildJunction([IO.FileSystemInfo] $Item, [string] $Root) {
    if ($Item -isnot [IO.DirectoryInfo] -or $Item.FullName -eq $Root) { return $false }
    $link = Get-Item -LiteralPath $Item.FullName -Force -ErrorAction Stop
    if ($link.LinkType -ne 'Junction') { return $false }
    $destinations = @($link.Target)
    return $destinations.Count -eq 1 -and (Test-CSweetResetWithin $destinations[0] $Root)
}

function Get-CSweetResetTree([string] $Path, [switch] $BuildOutput) {
    # Never traverse junctions, including links below a deletion target.
    $pending = [Collections.Generic.Stack[IO.FileSystemInfo]]::new()
    $pending.Push((Get-Item -LiteralPath $Path -Force))
    while ($pending.Count -gt 0) {
        $item = $pending.Pop()
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            if ($BuildOutput -and (Test-CSweetResetBuildJunction $item $Path)) {
                $item
                continue
            }
            throw "Reset refuses linked paths: $($item.FullName)"
        }
        $item
        if ($item -is [IO.DirectoryInfo]) {
            foreach ($child in $item.EnumerateFileSystemInfos()) { $pending.Push($child) }
        }
    }
}

function Add-CSweetResetRetainedPath([Collections.Generic.HashSet[string]] $Retained, [string] $Path, [string] $Root) {
    # Keep just the entry and the directory chain needed to reach it.
    if (-not (Test-CSweetResetWithin $Path $Root)) { throw "Cannot preserve '$Path' outside '$Root'." }
    while ($true) {
        $null = $Retained.Add($Path)
        if ($Path -ieq $Root) { break }
        $Path = [IO.Path]::GetDirectoryName($Path)
    }
}

function Remove-CSweetResetFilesystemTree([IO.FileSystemInfo[]] $Tree, [Collections.Generic.HashSet[string]] $Retained,
    [Collections.Generic.HashSet[string]] $OfficePayloadPaths) {
    # The inventory lists parents before children. Delete only those entries, from the leaves up.
    $root = $Tree[0].FullName
    $prefix = if ($root.StartsWith('\\')) { '\\?\UNC\' } else { '\\?\' }
    $offset = if ($root.StartsWith('\\')) { 2 } else { 0 }
    $extendedRoot = $prefix + $root.Substring($offset)
    for ($index = $Tree.Count - 1; $index -ge 0; $index--) {
        $item = $Tree[$index]
        $fullName = $item.FullName
        if ($null -ne $OfficePayloadPaths -and $OfficePayloadPaths.Contains($fullName)) { continue }
        if ($null -ne $Retained -and $Retained.Contains($fullName)) { continue }
        $extendedPath = $prefix + $fullName.Substring($offset)
        try {
            for ($path = $extendedPath; $path.Length -ge $extendedRoot.Length; $path = $path.Substring(0, $path.LastIndexOf('\'))) {
                $currentAttributes = [IO.File]::GetAttributes($path)
                if ($path -eq $extendedPath) { $attributes = $currentAttributes }
                if ($currentAttributes -band [IO.FileAttributes]::ReparsePoint) {
                    if ($path -eq $extendedPath -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                        (Test-CSweetResetBuildJunction $item $root)) { continue }
                    throw "A link appeared after inventory at '$path'."
                }
            }
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                if (-not ($attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Inventoried junction was replaced.' }
                [IO.Directory]::Delete($extendedPath, $false)
                continue
            }
            if ($attributes -band [IO.FileAttributes]::ReadOnly) {
                [IO.File]::SetAttributes($extendedPath, ($attributes -band (-bnot [IO.FileAttributes]::ReadOnly)))
            }
            if ($item -is [IO.DirectoryInfo]) {
                [IO.Directory]::Delete($extendedPath, $false)
            } else {
                [IO.File]::Delete($extendedPath)
            }
        } catch {
            if ($null -ne $Retained) {
                Add-CSweetResetRetainedPath $Retained $fullName $root
                Write-Warning "Skipped build output '$fullName'. $($_.Exception.Message)"
                continue
            }
            throw "Could not remove '$fullName'. $($_.Exception.Message) The reset may be partially applied. Close C-Sweet and any builds, then run a fresh preview."
        }
    }
}

function Get-CSweetResetBuildTargets([string] $Repository) {
    # Only conventional .NET project outputs and the repository's generated artifacts.
    # Never select arbitrary directories named bin/obj in user workspaces or node_modules.
    $artifacts = Join-Path $Repository 'artifacts'
    if (Test-Path -LiteralPath $artifacts) { $artifacts }
    # Git's index/ignore rules avoid walking all historical build output just to find projects.
    $projects = @(& git -C $Repository -c core.quotePath=false ls-files --cached --others --exclude-standard -- '*.csproj')
    if ($LASTEXITCODE -ne 0) { throw "Cannot inventory projects in $Repository" }
    foreach ($project in $projects | Select-Object -Unique) {
        if ($project -notmatch '^(src|tests|tools)/' -or $project -match '(^|/)(bin|obj|artifacts|node_modules)/') { continue }
        $directory = Split-Path -Parent (Join-Path $Repository $project)
        Assert-CSweetResetPath $directory $Repository
        foreach ($name in @('bin', 'obj', 'TestResults')) {
            $target = Join-Path $directory $name
            if (Test-Path -LiteralPath $target) { $target }
        }
    }
    $results = Join-Path $Repository 'TestResults'
    if (Test-Path -LiteralPath $results) { $results }
}

. (Join-Path $PSScriptRoot 'CSweet.ResetDevelopmentOutputs.ps1')

function Get-CSweetResetImageBuildTargets(
    [object[]] $Machines, [string[]] $Roots, [string] $ImageArtifactRoot,
    [string] $TemporaryRoot = ([IO.Path]::GetTempPath()),
    [string[]] $LegacyOfficeArtifactRoots = @()
) {
    # New-CSweetLinuxHyperVImage supplies csw-<12 hex> and image-<guid>/cidata.iso
    # to Packer. Packer keeps the live VM/disk in Temp/hyperv<digits>, not in its
    # eventual export directory. Require the selected C-Sweet seed as ownership
    # evidence, then add only that VM directory and its exact sibling disk.
    $imageSelected = @($Roots | Where-Object { Test-CSweetResetWithin $ImageArtifactRoot $_ }).Count -gt 0
    $selectedOfficeRoots = @($LegacyOfficeArtifactRoots | Where-Object {
        $officeRoot = $_; @($Roots | Where-Object { Test-CSweetResetWithin $officeRoot $_ }).Count -gt 0
    })
    if (-not $imageSelected -and $selectedOfficeRoots.Count -eq 0) { return }
    $temporary = [IO.Path]::GetFullPath($TemporaryRoot).TrimEnd('\', '/')
    $imageRoot = [IO.Path]::GetFullPath($ImageArtifactRoot).TrimEnd('\', '/')
    foreach ($vm in $Machines) {
        if (-not (Test-CSweetResetWithin $vm.Path $temporary)) { continue }
        $seedRoots = @()
        $seedPattern = ''
        if ($imageSelected -and $vm.Name -match '^csw-[0-9a-f]{12}$') {
            $seedRoots = @($imageRoot)
            $seedPattern = '^image-[0-9a-f]{32}\\cidata\.iso$'
        } elseif ($imageSelected -and $vm.Name -match '^CSweet-Linux-Image-Build-(image-[0-9a-f]{32})$') {
            $seedRoots = @($imageRoot)
            # Legacy names encode the run ID; a different run's seed is not evidence.
            $seedPattern = '^' + [regex]::Escape($Matches[1]) + '\\cidata\.iso$'
        } elseif ($selectedOfficeRoots.Count -gt 0 -and $vm.Name -match '^CSweet-Agent-Guest-Image-Build-([0-9]{8}-[0-9]{6}-[0-9a-f]{8})$') {
            $seedRoots = $selectedOfficeRoots
            $seedPattern = '^' + [regex]::Escape($Matches[1]) + '\\cidata\.iso$'
        } else { continue }
        $vmPath = [IO.Path]::GetFullPath($vm.Path).TrimEnd('\', '/')
        $buildDirectory = Split-Path -Parent $vmPath
        if ((Split-Path -Leaf $vmPath) -cne $vm.Name -or
            (Split-Path -Leaf $buildDirectory) -notmatch '^hyperv[0-9]+$' -or
            (Split-Path -Parent $buildDirectory) -ine $temporary) { continue }
        $seed = @($vm | Get-VMDvdDrive | Where-Object {
            $path = [string]$_.Path
            foreach ($root in $seedRoots) {
                if (-not (Test-CSweetResetWithin $path $root)) { continue }
                $relative = [IO.Path]::GetFullPath($path).Substring([IO.Path]::GetFullPath($root).TrimEnd('\').Length).TrimStart('\')
                if ($relative -match $seedPattern -and (Test-Path -LiteralPath $path -PathType Leaf)) { return $true }
            }
            return $false
        })
        if ($seed.Count -ne 1) { continue }
        $disks = @($vm | Get-VMHardDiskDrive)
        $diskPath = Join-Path $buildDirectory ($vm.Name + '.vhdx')
        if ($disks.Count -ne 1 -or -not (Test-CSweetResetAbsolutePath $disks[0].Path) -or
            [IO.Path]::GetFullPath($disks[0].Path) -ine $diskPath -or @($vm | Get-VMSnapshot).Count -ne 0) { continue }
        foreach ($path in @($vmPath, $diskPath)) {
            [pscustomobject]@{ Path = $path; Boundary = $buildDirectory; Kind = 'Temporary C-Sweet image build' }
        }
    }
}

function Test-CSweetResetMissingLocalDisk([string] $Path) {
    if ($Path -notmatch '^[A-Za-z]:\\') { return $false }
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Path))
    if ($drive.DriveType -ne 'Fixed' -or -not $drive.IsReady) { return $false }
    try { $null = [IO.File]::GetAttributes($Path) }
    catch [IO.FileNotFoundException] { return $true }
    catch [IO.DirectoryNotFoundException] { return $true }
    return $false
}

function Test-CSweetResetPublisherFixture([IO.FileInfo] $File) {
    # Publisher validation writes these two literal payloads under a VHDX filename.
    # Inspect only candidates in Git-checked build output, never VM attachments.
    if ($File.Name -ine 'csweet-agent-guest.vhdx' -or $File.Length -notin @(15, 22)) { return $false }
    $reader = [IO.BinaryReader]::new($File.OpenRead())
    try {
        $payload = [Text.Encoding]::ASCII.GetString($reader.ReadBytes(23))
        return $payload -cin @('runtime fixture', 'runtime fixturealtered')
    } finally { $reader.Dispose() }
}

function Assert-CSweetResetDiskAvailable([string] $Path, [Collections.Generic.HashSet[string]] $PlannedVmDisks) {
    try {
        $disk = Get-VHD -Path $Path -ErrorAction Stop
        if ($disk.Attached -isnot [bool]) { throw 'Hyper-V returned no attachment status.' }
    } catch { throw "Cannot verify VHD attachment for '$Path'. $($_.Exception.Message)" }
    if (-not $disk.Attached) { return }
    if ($null -eq $PlannedVmDisks -or !$PlannedVmDisks.Contains($Path)) {
        throw "VHD is still attached outside the planned VM teardown. Release it before resetting: $Path"
    }
    # A host disk number takes precedence even if a VM also references this image.
    if (!$disk.PSObject.Properties['DiskNumber'] -or $null -ne $disk.DiskNumber) {
        throw "Cannot exclude a host mount. Verify and release the host attachment first: $Path"
    }
}

function Test-CSweetResetOfficeDownload([IO.FileInfo] $File, [string[]] $OfficeArchives, [string] $DownloadsRoot) {
    if ($File.FullName -in $OfficeArchives) { return $true }
    if (!$DownloadsRoot -or !$File.Directory.Parent -or $File.Directory.Parent.FullName -ine $DownloadsRoot) { return $false }
    $version = $File.Directory.Name
    return $version -match '^\d+\.\d+\.\d+$' -and
        $File.Name -match ('^csweet-office-' + [regex]::Escape($version) + '-(windows-x64\.msi|[1-9][0-9]*\.cab)$')
}

function Remove-CSweetResetTarget($Target, [Collections.Generic.HashSet[string]] $RetainedBuildPaths, [string[]] $OfficeArchives, [string] $DownloadsRoot, [string] $LogRepository) {
    if (-not (Test-Path -LiteralPath $Target.Path)) { return }
    Assert-CSweetResetPath $Target.Path $Target.Boundary
    if ($Target.Kind -eq 'Aspire stdout') {
        if (!(Test-CSweetResetAspireLog $Target.Path $Target.Boundary $LogRepository)) { throw 'Aspire run ownership changed.' }
        # Acquire exclusive access and unlink on the same handle.
        $log = [IO.FileStream]::new($Target.Path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
            [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
        $log.Dispose()
        return
    }
    if ($Target.Kind -in @('Scratch build','Hidden build output')) {
        $directory = [IO.DirectoryInfo]::new($Target.Path)
        if ($Target.Kind -eq 'Hidden build output') {
            for ($ancestor = $directory.Parent; $ancestor.FullName -ine $Target.Repository; $ancestor = $ancestor.Parent) {
                if ($ancestor.GetFileSystemInfos('.git').Length) { throw "Nested checkout at '$($ancestor.FullName)'." }
            }
        }
        if (!(Test-CSweetResetOutputDirectory $directory -Scratch:($Target.Kind -eq 'Scratch build'))) { throw 'Build layout changed.' }
    }
    if ($Target.Repository) { Assert-CSweetResetBuildUntracked $Target.Repository $Target.Path }
    $officePayloadPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    # Finish the second inventory before removing any entry in this target.
    $tree = @(Get-CSweetResetTree $Target.Path -BuildOutput:([bool]$Target.Repository) | ForEach-Object {
        if (!$Target.Repository -and $OfficeArchives -and $_ -is [IO.FileInfo] -and (Test-CSweetResetOfficeDownload $_ $OfficeArchives $DownloadsRoot)) {
            Add-CSweetResetRetainedPath $officePayloadPaths $_.FullName $Target.Path
        }
        if ($_ -is [IO.FileInfo] -and $_.Extension -match '^\.(a?vhdx?)$' -and
            -not ($Target.Repository -and ($RetainedBuildPaths.Contains($_.FullName) -or (Test-CSweetResetPublisherFixture $_)))) {
            $disk = $_.FullName
            try {
                Assert-CSweetResetDiskAvailable $disk
            } catch {
                if (!$Target.Repository) { throw }
                Add-CSweetResetRetainedPath $RetainedBuildPaths $disk $Target.Path
                Write-Warning "Preserving build disk '$disk'. $($_.Exception.Message)"
            }
        }
        $_
    })
    if ($tree.Count) {
        if ($Target.Repository) { Remove-CSweetResetFilesystemTree $tree -Retained $RetainedBuildPaths }
        else { Remove-CSweetResetFilesystemTree $tree -OfficePayloadPaths $officePayloadPaths }
    }
    if ((Test-Path -LiteralPath $Target.Path) -and !$officePayloadPaths.Contains($Target.Path) -and !($Target.Repository -and $RetainedBuildPaths.Contains($Target.Path))) {
        throw "Reset did not completely remove $($Target.Path)"
    }
}

function Get-CSweetResetVmPlan([object[]] $Machines, [string[]] $Roots) {
    $plan = [Collections.Generic.List[object]]::new()
    $failures = [Collections.Generic.List[string]]::new()
    foreach ($vm in $Machines) {
        try {
            $paths = @($vm.Path, $vm.ConfigurationLocation, $vm.SnapshotFileLocation, $vm.SmartPagingFilePath) |
                Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique
            $currentDisks = @($vm | Get-VMHardDiskDrive | Select-Object -ExpandProperty Path)
            $media = $currentDisks + @($vm | Get-VMDvdDrive | Select-Object -ExpandProperty Path)
            foreach ($snapshot in @($vm | Get-VMSnapshot)) {
                $media += @($snapshot | Get-VMHardDiskDrive | Select-Object -ExpandProperty Path)
                $media += @($snapshot | Get-VMDvdDrive | Select-Object -ExpandProperty Path)
            }
            $parents = @()
            $activeDisks = @()
            # Parent VHDs may live under a selected image cache even if the child is elsewhere.
            foreach ($disk in @($media | Where-Object { $_ -match '\.(a?vhdx?)$' } | Select-Object -Unique)) {
                # Checkpoint-only references count for ownership but cannot explain an active mount.
                $active = [string]$vm.State -in @('Running', 'Paused') -and $disk -in $currentDisks
                $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
                $parent = $disk
                while ($parent) {
                    if (-not $seen.Add($parent)) { throw "Cyclic VHD chain: $disk" }
                    if ($active) { $activeDisks += $parent }
                    try { $parent = (Get-VHD -Path $parent -ErrorAction Stop).ParentPath }
                    catch {
                        # A stale attachment on a powered-off VM has no child VHD to inspect.
                        # Keep the configured path in the ownership check below.
                        if ($parent -eq $disk -and [string]$vm.State -eq 'Off' -and
                            (Test-CSweetResetMissingLocalDisk $disk)) { break }
                        throw "Cannot inspect VHD '$parent' in the chain for '$disk'. $($_.Exception.Message)"
                    }
                    if ($parent) { $parents += $parent }
                }
            }
            $allPaths = @($paths) + @($media | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            $inside = @($allPaths | Where-Object {
                $path = $_; @($Roots | Where-Object { Test-CSweetResetWithin $path $_ }).Count -gt 0
            })
            $sharedParents = @($parents | Where-Object {
                $path = $_; @($Roots | Where-Object { Test-CSweetResetWithin $path $_ }).Count -gt 0
            })
            if ($inside.Count -eq 0 -and $sharedParents.Count -eq 0) { continue }
            # A shared base disk alone never establishes ownership of a VM.
            $ownedLocation = @($Roots | Where-Object { Test-CSweetResetWithin $vm.Path $_ }).Count -gt 0
            if (-not $ownedLocation -or $inside.Count -ne $allPaths.Count) {
                $external = @($allPaths | Where-Object {
                    $path = $_; @($Roots | Where-Object { Test-CSweetResetWithin $path $_ }).Count -eq 0
                } | Select-Object -Unique)
                throw "VM '$($vm.Name)' has shared/external paths. Resolve its storage before resetting. External paths: $($external -join '; '). Selected storage references: $(($inside + $sharedParents | Select-Object -Unique) -join '; ')"
            }
            $plan.Add([pscustomobject]@{ Name = $vm.Name; Id = $vm.Id; Path = $vm.Path; State = [string]$vm.State; ActiveDisks = $activeDisks })
        } catch { $failures.Add("$($vm.Name): $($_.Exception.Message)") }
    }
    if ($failures.Count -gt 0) { throw ("VM inventory has $($failures.Count) blocker(s):`n" + ($failures -join "`n")) }
    $plan
}

function Test-CSweetResetAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { return ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
    finally { $identity.Dispose() }
}

function Test-CSweetResetHyperVAvailable { return $null -ne (Get-Module -ListAvailable Hyper-V) }

function Get-CSweetResetRetirementTasks {
    @(Get-ScheduledTask -TaskPath '\' -ErrorAction Stop | Where-Object { $_.TaskName -like 'CSweet.Compute.Retire.*' })
}

function Get-CSweetResetRetirementTaskPlan([object[]] $Tasks, [string] $MachineRoot) {
    foreach ($task in $Tasks) {
        if ($task.TaskPath -cne '\' -or $task.TaskName -cnotmatch '^CSweet\.Compute\.Retire\.([0-9a-f]{32})$') {
            throw 'Unrecognized C-Sweet retirement task. Inspect its ownership before reset.'
        }
        $business = $Matches[1]
        $script = Join-Path $MachineRoot ('ComputeRetirement\' + $business + '\retire.ps1')
        Assert-CSweetResetPath $script $MachineRoot
        $expectedExecutable = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $expectedArguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $script + '"'
        $actions = @($task.Actions)
        if ($actions.Count -ne 1 -or $actions[0].Execute -ine $expectedExecutable -or $actions[0].Arguments -cne $expectedArguments) {
            throw "Retirement task $($task.TaskName) has an unexpected action. Inspect it before reset."
        }
        [pscustomobject]@{ TaskName = $task.TaskName; TaskPath = $task.TaskPath }
    }
}

function Get-CSweetResetTrackedFiles([string] $Repository, [string] $Path) {
    $tracked = @(& git -C $Repository --literal-pathspecs ls-files -- $Path)
    if ($LASTEXITCODE -ne 0) { throw "Failed Git inventory: $Path" }
    $tracked
}

function Assert-CSweetResetBuildUntracked([string] $Repository, [string] $Path) {
    if (@(Get-CSweetResetTrackedFiles $Repository $Path).Count -gt 0) { throw "Refusing build cleanup with tracked files: $Path" }
}

. (Join-Path $PSScriptRoot 'Initialize-ComputeStorage.ps1')

function Assert-CSweetResetComputeRoot([string] $Root) {
    Assert-CSweetResetPath $Root $Root
    if (Test-Path -LiteralPath $Root) {
        foreach ($entry in Get-ChildItem -LiteralPath $Root -Force -ErrorAction Stop) {
            if (!$entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $entry.Name -notmatch '^(?:prepared|base|build|workloads-[0-9a-f]{32}-[0-9a-f]{32})$') {
                throw "Unexpected item in registered Compute storage. Review before reset: $($entry.FullName)"
            }
        }
    }
}

function Get-CSweetResetComputeVolumes {
    $registrations = 'HKLM:\SOFTWARE\CSweet\Compute\StorageVolumes'
    if (!(Test-Path -LiteralPath $registrations)) { return }
    foreach ($key in Get-ChildItem -LiteralPath $registrations -ErrorAction Stop) {
        $volumeId = '\\?\Volume{' + $key.PSChildName + '}\'
        $registration = Get-ComputeStorageRegistration $volumeId
        $root = Resolve-ComputeStorageRoot $volumeId
        Assert-CSweetResetComputeRoot $root
        [pscustomobject]@{ VolumeId = $volumeId; Root = $root; Registration = $registration }
    }
}

function Invoke-CSweetLocalReset {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [switch] $Apply, [switch] $IncludeBuildOutputs, [switch] $IncludeUserData,
        [switch] $ResetDatabase, [switch] $All,
        [string] $RepositoryRoot, [switch] $KeepOfficePayload
    )
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'This reset supports Windows development installations only.' }
    # Resolve after parameter binding: Windows PowerShell 5.1 can expose an empty
    # PSScriptRoot while evaluating a parameter default through -File.
    if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) { $RepositoryRoot = Split-Path -Parent $PSScriptRoot }
    if ($All) { $IncludeBuildOutputs = $true; $IncludeUserData = $true; $ResetDatabase = $true }
    Write-Host 'Discovering default C-Sweet reset targets (read-only)...'
    $RepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot)
    if (-not (Test-Path -LiteralPath (Join-Path $RepositoryRoot 'src\CSweet.AppHost\CSweet.AppHost.csproj'))) {
        throw 'RepositoryRoot must be the C-Sweet headquarters checkout.'
    }
    $parent = Split-Path -Parent $RepositoryRoot
    $machineRoot = Join-Path $env:ProgramData 'CSweet'
    $installRoot = Join-Path $env:ProgramFiles 'CSweet'
    $localRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CSweet'
    $systemOfficeBundle = Join-Path $machineRoot 'Office\setup\release-cache\windows-x64\package.zip'
    $setupBundle = Join-Path $machineRoot 'Setup\release-cache\windows-x64\package.zip'
    $relocateSystemBundle = $KeepOfficePayload -and (Test-Path -LiteralPath $systemOfficeBundle -PathType Leaf)
    $targets = [Collections.Generic.List[object]]::new()
    $blockers = [Collections.Generic.List[string]]::new()
    $skipped = [Collections.Generic.List[string]]::new()
    $services = @(); $vms = @(); $containers = @(); $retirementTasks = @(); $volumePresent = $null
    function Add-Target([string] $Path, [string] $Boundary, [string] $Kind, [string] $Repo = '') {
        if (Test-Path -LiteralPath $Path) {
            $targets.Add([pscustomobject]@{ Path = [IO.Path]::GetFullPath($Path); Boundary = $Boundary; Kind = $Kind; Repository = $Repo; GiB = $null })
        }
    }
    foreach ($name in @('AgentRuntime', 'Compute', 'ComputeBusinesses', 'ComputeImages', 'ComputeRetirement', 'Diagnostics', 'Setup', 'Office', 'SatelliteOffice', 'ExecutionNode')) {
        Add-Target (Join-Path $machineRoot $name) $machineRoot 'Runtime'
    }
    foreach ($name in @('Office', 'SatelliteOffice', 'ExecutionNode')) {
        Add-Target (Join-Path $installRoot $name) $installRoot 'Installed office'
    }
    $computeVolumes = @()
    try {
        $computeVolumes = @(Get-CSweetResetComputeVolumes)
        foreach ($volume in $computeVolumes) { Add-Target $volume.Root $volume.Root 'Registered Compute storage' }
    } catch { $blockers.Add('Compute storage inventory failed: ' + $_.Exception.Message) }
    $officeStorageKey = 'HKLM:\SOFTWARE\CSweet\Office\Storage'
    $officeDataRoots = @(Join-Path $machineRoot 'Office')
    $keepUninstallerBundle = $false
    if (Test-Path -LiteralPath $officeStorageKey) {
        try {
            $officeStorageHelper = Join-Path $parent 'CSweet.Office\scripts\windows\CSweet.OfficeStorage.ps1'
            if (-not (Test-Path -LiteralPath $officeStorageHelper)) { throw 'The Office storage resolver is required to inventory its selected drive.' }
            . $officeStorageHelper
            $officeStorage = Resolve-CSweetOfficeStorage -SkipSpaceCheck
            $officeDataRoots += $officeStorage.DataRoot
            $keepUninstallerBundle = $KeepOfficePayload -and $officeStorage.DataRoot -ine $officeDataRoots[0] -and
                (Test-Path -LiteralPath (Join-Path $officeStorage.DataRoot 'setup\release-cache\windows-x64\package.zip') -PathType Leaf)
            foreach ($officePath in @($officeStorage.InstallRoot, $officeStorage.DataRoot)) {
                if (@($targets | Where-Object { $_.Path -eq $officePath }).Count -eq 0) {
                    Add-Target $officePath ([IO.Path]::GetDirectoryName($officePath)) 'Installed office'
                }
            }
        } catch { $blockers.Add('Office storage inventory failed: ' + $_.Exception.Message) }
    }
    $officeArchives = @()
    $downloadsRoot = $null
    if ($KeepOfficePayload) {
        # Receive-CSweetOfficeAsset uses one archive per asset kind on the chosen staging drive.
        $officeArchives += Join-Path $machineRoot 'Setup\release-cache\windows-support\package.zip'
        $officeArchives += $setupBundle
        foreach ($root in $officeDataRoots | Select-Object -Unique) {
            $officeArchives += Join-Path $root 'setup\release-cache\windows-x64\package.zip'
        }
        if ($IncludeUserData) { $downloadsRoot = Join-Path $localRoot 'Downloads' }
    }
    if ($IncludeUserData) {
        Add-Target $localRoot $localRoot 'User data INCLUDING repositories, media and secrets'
        Add-Target (Join-Path $RepositoryRoot '.csweet') $RepositoryRoot 'Fallback user data'
        Add-Target (Join-Path ([IO.Path]::GetTempPath()) 'csweet-git') ([IO.Path]::GetTempPath()) 'Temporary Git workspaces'
    }
    else {
        foreach ($name in @('agent-build-logs', 'agent-source-archives', 'ComputeSetup', 'crashes', 'Setup', 'workspace-snapshots', 'ExecutionNode')) {
            Add-Target (Join-Path $localRoot $name) $localRoot 'Cache / runtime state'
        }
    }
    if ($IncludeBuildOutputs) {
        $scratchRoot = 'C:\tmp'
        $temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
        try {
            Get-CSweetResetScratchBuildTargets $scratchRoot | ForEach-Object { Add-Target $_ $scratchRoot 'Scratch build' }
        } catch { $skipped.Add("Incomplete scratch build discovery. $($_.Exception.Message)") }
        try {
            Get-CSweetResetAspireLogs $temporaryRoot $RepositoryRoot | ForEach-Object { Add-Target $_ $temporaryRoot 'Aspire stdout' }
        } catch { $skipped.Add("Incomplete Aspire log discovery. $($_.Exception.Message)") }
        $repos = @($RepositoryRoot) + @(Get-ChildItem -LiteralPath $parent -Directory | Where-Object {
            $_.Name -like 'CSweet.*' -or $_.Name -eq 'CSweetAgentSdk'
        } | Select-Object -ExpandProperty FullName)
        foreach ($repo in $repos | Select-Object -Unique) {
            try {
                Assert-CSweetResetPath $repo $parent
                if (-not (Test-Path -LiteralPath (Join-Path $repo '.git'))) { continue }
                foreach ($target in Get-CSweetResetBuildTargets $repo) { Add-Target $target $repo 'Generated build output' $repo }
                Get-CSweetResetHiddenBuildTargets $repo | ForEach-Object { Add-Target $_ $repo 'Hidden build output' $repo }
            } catch { $skipped.Add("Skipping build discovery in '$repo'. $($_.Exception.Message)") }
        }
    }
    $hyperVAvailable = $false
    $hyperVInventoryComplete = $false
    $machines = @()
    try {
        $hyperVAvailable = Test-CSweetResetHyperVAvailable
        if ($hyperVAvailable) {
            Import-Module Hyper-V
            $machines = @(Get-VM)
            if ($IncludeBuildOutputs) {
                $imageArtifactRoot = Join-Path $parent 'CSweet.Isolation\artifacts\linux-images'
                $legacyOfficeRoots = @('CSweet.Office', 'CSweet.SatelliteOffice') | ForEach-Object { Join-Path $parent ($_ + '\artifacts\windows-test') }
                foreach ($target in Get-CSweetResetImageBuildTargets $machines @($targets | Select-Object -ExpandProperty Path) $imageArtifactRoot -LegacyOfficeArtifactRoots $legacyOfficeRoots) {
                    Add-Target $target.Path $target.Boundary $target.Kind
                }
            }
        }
        $hyperVInventoryComplete = $true
    } catch { $blockers.Add('Hyper-V discovery failed: ' + $_.Exception.Message) }
    $disks = [Collections.Generic.List[object]]::new()
    $retainedBuildPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $preserved = [Collections.Generic.List[object]]::new()
    $unverifiedBuildTargets = [Collections.Generic.List[object]]::new()
    Write-Host "Measuring $($targets.Count) folders; large build trees can take several minutes..."
    $targetIndex = 0
    foreach ($target in $targets) {
        Write-Progress -Activity 'Measuring C-Sweet reset targets' -Status $target.Path -PercentComplete (100 * $targetIndex++ / $targets.Count)
        try {
            Assert-CSweetResetPath $target.Path $target.Boundary
            if ($target.Repository) {
                if (@(Get-CSweetResetTrackedFiles $target.Repository $target.Path).Count -gt 0) {
                    $preserved.Add($target)
                    continue
                }
            }
            [long]$bytes = 0
            Get-CSweetResetTree $target.Path -BuildOutput:([bool]$target.Repository) | ForEach-Object {
                if ($_ -is [IO.FileInfo]) {
                    if ($KeepOfficePayload -and !$target.Repository -and (Test-CSweetResetOfficeDownload $_ $officeArchives $downloadsRoot)) {
                        if ($relocateSystemBundle -and $_.FullName -eq $systemOfficeBundle) {
                            Write-Host "PRESERVED (Office download): $systemOfficeBundle -> $setupBundle"
                        } elseif ($relocateSystemBundle -and $_.FullName -eq $setupBundle) {
                            Write-Host "REPLACED by the Office-staged bundle: $setupBundle"
                            $bytes += $_.Length
                        } else { Write-Host "PRESERVED (Office download): $($_.FullName)" }
                        return
                    }
                    $bytes += $_.Length
                    if ($_.Extension -match '^\.(a?vhdx?)$' -and
                        -not ($target.Repository -and (Test-CSweetResetPublisherFixture $_))) {
                        $disks.Add([pscustomobject]@{ Path = $_.FullName; Target = $target; Bytes = $_.Length })
                    }
                }
            }
            $target.GiB = $bytes / 1GB
        } catch {
            if (!$target.Repository) { $blockers.Add($_.Exception.Message); continue }
            $unverifiedBuildTargets.Add($target)
            $skipped.Add("Skipping build target '$($target.Path)'. $($_.Exception.Message)")
        }
    }
    Write-Progress -Activity 'Measuring C-Sweet reset targets' -Completed
    $excluded = $preserved.ToArray() + $unverifiedBuildTargets.ToArray()
    foreach ($target in $excluded) { $null = $targets.Remove($target) }
    # A skipped tree must not be reachable through another selected root.
    foreach ($target in $excluded) {
        foreach ($other in $targets) {
            if ((Test-CSweetResetWithin $target.Path $other.Path) -or (Test-CSweetResetWithin $other.Path $target.Path)) {
                $blockers.Add("Preserved target '$($target.Path)' overlaps selected target '$($other.Path)'.")
            }
        }
    }
    try {
        $allServices = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'CSweet%'")
        $services = @($allServices | Where-Object {
            $_.Name -match '^CSweet\.(Compute\.HyperV(\.[0-9a-f]{32})?|Office\.(Node|RuntimeHost|Maintenance)|SatelliteOffice\.(Node|RuntimeHost)|ExecutionNode(\..+)?)$'
        })
        if ($services.Count -ne $allServices.Count) { throw 'Unrecognized C-Sweet services exist; inspect them before reset.' }
        foreach ($service in $services) {
            $match = [regex]::Match($service.PathName, '^"([^"\r\n]+\.exe)"(?:\s|$)|^(\S+\.exe)(?:\s|$)')
            $exe = if ($match.Groups[1].Success) { $match.Groups[1].Value } else { $match.Groups[2].Value }
            if (-not $match.Success -or @($targets | Where-Object { Test-CSweetResetWithin $exe $_.Path }).Count -eq 0) {
                throw "Service $($service.Name) uses an external/unrecognized executable; inspect it before reset."
            }
        }
        # AppHost and setup must be closed by the operator, not killed by broad process names.
        $active = @(Get-CimInstance Win32_Process | Where-Object {
            $_.ProcessId -ne $PID -and ($_.Name -match '^CSweet\.' -or
                ($IncludeBuildOutputs -and $_.Name -match '^packer(?:-plugin-hyperv.*)?\.exe$') -or
                $_.CommandLine -match '(?i)(dotnet.+CSweet|Start-CSweet|Initialize-CSweet|Install-Compute|packer.+csweet)') -and
            $_.ProcessId -notin @($services | Select-Object -ExpandProperty ProcessId)
        })
        if ($active.Count -gt 0) { $blockers.Add('Close C-Sweet / build / setup processes first: ' + (($active | ForEach-Object { "$($_.Name) PID=$($_.ProcessId)" }) -join ', ')) }
    } catch { $blockers.Add('Service/process inventory failed: ' + $_.Exception.Message) }
    try {
        if ($hyperVAvailable -and $hyperVInventoryComplete) {
            $vms = @(Get-CSweetResetVmPlan $machines @($targets | Select-Object -ExpandProperty Path))
            $plannedVmDisks = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            foreach ($vm in $vms) { foreach ($path in $vm.ActiveDisks) { $null = $plannedVmDisks.Add($path) } }
            foreach ($entry in $disks) {
                if ($unverifiedBuildTargets.Contains($entry.Target)) { continue }
                $disk = $entry.Path
                try {
                    Assert-CSweetResetDiskAvailable $disk $plannedVmDisks
                } catch {
                    if (!$entry.Target.Repository) { $blockers.Add("Hyper-V inventory failed for '$disk'. $($_.Exception.Message)"); continue }
                    Add-CSweetResetRetainedPath $retainedBuildPaths $disk $entry.Target.Path
                    $skipped.Add("Preserving build disk '$disk'. $($_.Exception.Message)")
                    $entry.Target.GiB -= $entry.Bytes / 1GB
                }
            }
        } elseif (-not $hyperVAvailable -and ($disks.Count -gt 0 -or $services.Count -gt 0)) { throw 'Hyper-V module unavailable; cannot verify VM/disk ownership.' }
    } catch { $blockers.Add('Hyper-V inventory failed: ' + $_.Exception.Message) }
    try { $retirementTasks = @(Get-CSweetResetRetirementTaskPlan @(Get-CSweetResetRetirementTasks) $machineRoot) }
    catch { $blockers.Add('Retirement task inventory failed: ' + $_.Exception.Message) }
    # The existing Office uninstaller owns registry / service privilege cleanup.
    $officeUninstaller = Join-Path $parent 'CSweet.Office\scripts\windows\Uninstall-CSweetOffice.ps1'
    $hasOffice = @($targets | Where-Object { $_.Kind -eq 'Installed office' -or $_.Path -in @((Join-Path $machineRoot 'Office'), (Join-Path $machineRoot 'SatelliteOffice')) }).Count -gt 0 -or
        @($services | Where-Object { $_.Name -match '^CSweet\.(Office|SatelliteOffice)\.' }).Count -gt 0
    if ($hasOffice -and -not (Test-Path -LiteralPath $officeUninstaller)) { $blockers.Add('The sibling CSweet.Office uninstall script is required.') }
    elseif ($hasOffice -and $keepUninstallerBundle -and !(Get-Command $officeUninstaller).Parameters.ContainsKey('KeepOfficePayload')) {
        $blockers.Add('Update the sibling CSweet.Office checkout to an uninstaller that supports -KeepOfficePayload.')
    }
    $officeProduct = Get-ItemProperty -LiteralPath 'HKLM:\Software\CSweet\Office' -Name ProductCode -ErrorAction SilentlyContinue
    if ($officeProduct) {
        $blockers.Add('MSI-installed Office detected. Uninstall it through Windows Installed apps / C-Sweet Office removal, then preview again.')
    }
    if ($ResetDatabase) {
        try {
            # Never point a reset at a remote daemon or inherit a context/host override.
            if ($env:DOCKER_HOST -or $env:DOCKER_CONTEXT) { throw 'Clear DOCKER_HOST / DOCKER_CONTEXT before resetting the local database.' }
            $context = @(& docker context inspect | ConvertFrom-Json)
            if ($LASTEXITCODE -ne 0 -or $context.Count -ne 1 -or $context[0].Endpoints.docker.Host -notlike 'npipe://*') {
                throw 'Database reset requires a local Windows named-pipe Docker context.'
            }
            $volumeInventoryError = 'Could not list volumes on the local Docker engine. Start Docker Desktop if it is stopped, then check that "docker volume ls" works in this PowerShell window before running the reset again.'
            try { $volumes = @(& docker volume ls --format '{{.Name}}') }
            catch { throw $volumeInventoryError }
            if ($LASTEXITCODE -ne 0) { throw $volumeInventoryError }
            $volumePresent = 'csweet-aspire-postgres' -in $volumes
            if ($volumePresent) {
                $containers = @(& docker ps -a --filter 'volume=csweet-aspire-postgres' --format '{{.ID}}')
                if ($LASTEXITCODE -ne 0) { throw 'Database container inventory failed.' }
                foreach ($id in $containers) {
                    $info = @(& docker inspect $id | ConvertFrom-Json)
                    if ($LASTEXITCODE -ne 0 -or $info[0].Config.Image -notmatch '^(docker.io/)?(library/)?postgres[:@]') {
                        throw "Non-Postgres container uses the database volume: $id"
                    }
                }
            }
        } catch {
            $volumePresent = $null
            $skipped.Add('Skipping database reset: ' + $_.Exception.Message)
        }
    }
    Write-Host "Local reset for ALL C-Sweet businesses. User root: $localRoot"
    $targets | Select-Object Kind, @{n='GiB';e={if ($null -ne $_.GiB) { [math]::Round($_.GiB, 2) }}}, Path | Format-Table -AutoSize -Wrap | Out-Host
    $services | Select-Object Name, State | Format-Table -AutoSize -Wrap | Out-Host
    $retirementTasks | Format-Table -AutoSize -Wrap | Out-Host
    $vms | Select-Object Name, Id, Path, State | Format-Table -AutoSize -Wrap | Out-Host
    foreach ($target in $preserved) { Write-Host "PRESERVED (contains tracked files): $($target.Path)" }
    if ($ResetDatabase) {
        if ($null -eq $volumePresent) {
            Write-Host 'Aspire database inventory: unknown'
        } else {
            Write-Host "Aspire database volume present: $volumePresent; Postgres containers: $($containers -join ', ')"
        }
    }
    [double]$measuredGiB = 0
    foreach ($target in $targets) { if ($null -ne $target.GiB) { $measuredGiB += $target.GiB } }
    Write-Host ('Selected files: {0:N2} GiB (logical sizes; preserved disks, unknown folders and Docker are excluded).' -f $measuredGiB)
    foreach ($reason in $skipped) { Write-Warning $reason }
    foreach ($blocker in $blockers) { Write-Warning $blocker }
    if (-not $Apply) { Write-Host 'PREVIEW ONLY. No resources changed. Add -Apply only after reviewing the targets and resolving blockers.'; return }
    if ($blockers.Count -gt 0) { throw 'Reset blocked by incomplete/unsafe inventory. No resources changed.' }
    if (-not (Test-CSweetResetAdministrator)) { throw 'Run Windows PowerShell 5.1 or later as Administrator under the same development user.' }
    if (-not $PSCmdlet.ShouldProcess('ALL listed local C-Sweet resources', 'Permanently reset; discard workloads and require fresh enrollment')) { return }

    # Quiesce services before VMs and delete data only after unregistering its owners.
    foreach ($service in $services) {
        Set-Service -Name $service.Name -StartupType Disabled
        Stop-Service -Name $service.Name -Force
        (Get-Service -Name $service.Name).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
    # Services can no longer register new retry tasks. Rebuild and validate the task plan before file deletion.
    $freshTasks = @(Get-CSweetResetRetirementTaskPlan @(Get-CSweetResetRetirementTasks) $machineRoot)
    foreach ($task in $freshTasks) {
        Stop-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath -ErrorAction Stop
        Unregister-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath -Confirm:$false -ErrorAction Stop
    }
    $freshVms = @()
    if ($hyperVAvailable) { $freshVms = @(Get-CSweetResetVmPlan @(Get-VM) @($targets | Select-Object -ExpandProperty Path)) }
    if (@(Compare-Object @($vms | ForEach-Object { "$($_.Id)|$($_.Path)" } | Sort-Object) @($freshVms | ForEach-Object { "$($_.Id)|$($_.Path)" } | Sort-Object)).Count -gt 0) {
        throw 'VM inventory changed. Services remain stopped; preview again.'
    }
    foreach ($vm in $freshVms) {
        $current = Get-VM -Id $vm.Id
        if ([string]$current.State -ne 'Off') { Stop-VM -VM $current -TurnOff -Force -Confirm:$false }
        Remove-VM -VM $current -Force -Confirm:$false
    }
    # The Office uninstaller can remove disks itself. Require actual detachment before
    # handing it control, including for a parent shared by several planned VMs.
    foreach ($entry in $disks) {
        if (!$entry.Target.Repository -and (Test-Path -LiteralPath $entry.Path -PathType Leaf)) {
            Assert-CSweetResetDiskAvailable $entry.Path
        }
    }
    # A remaining system Office data root makes the next fresh-install probe report 'unsafe'.
    # Move its old cache into the regular machine setup cache on the same volume before uninstall.
    if ($relocateSystemBundle) {
        Assert-CSweetResetPath $systemOfficeBundle $machineRoot
        Assert-CSweetResetPath $setupBundle $machineRoot
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($setupBundle))
        if ([IO.File]::Exists($setupBundle)) {
            [IO.File]::Replace($systemOfficeBundle, $setupBundle, [NullString]::Value)
        } else { [IO.File]::Move($systemOfficeBundle, $setupBundle) }
    }
    if ($hasOffice) {
        $uninstallOptions = @{}
        if ($keepUninstallerBundle) { $uninstallOptions.KeepOfficePayload = $true }
        & $officeUninstaller -Force -Elevated @uninstallOptions
    }
    foreach ($service in $services) {
        if (Get-Service -Name $service.Name -ErrorAction SilentlyContinue) {
            & "$env:SystemRoot\System32\sc.exe" delete $service.Name | Out-Host
            if ($LASTEXITCODE -notin @(0, 1060)) { throw "Failed to remove service $($service.Name); data retained." }
        }
    }
    if ($ResetDatabase -and $volumePresent) {
        try {
            foreach ($id in $containers) {
                & docker rm -f $id | Out-Host
                if ($LASTEXITCODE -ne 0) { throw "Failed to remove database container '$id'." }
            }
            & docker volume rm csweet-aspire-postgres | Out-Host
            if ($LASTEXITCODE -ne 0) { throw 'Failed to remove the database volume.' }
        } catch {
            $skipped.Add("Database reset incomplete. $($_.Exception.Message)")
            Write-Warning $skipped[-1]
        }
    }
    foreach ($target in $targets) {
        if ($target.Kind -eq 'Registered Compute storage') {
            $volume = $computeVolumes | Where-Object Root -eq $target.Path
            if ((Resolve-ComputeStorageRoot $volume.VolumeId) -ine $target.Path) { throw 'Compute volume mount changed. Preview again.' }
            Assert-CSweetResetComputeRoot $target.Path
        }
        try {
            Remove-CSweetResetTarget $target $retainedBuildPaths $officeArchives $downloadsRoot $RepositoryRoot
        } catch {
            if (!$target.Repository -and $target.Kind -notin @('Scratch build','Aspire stdout')) { throw }
            $skipped.Add("Skipped remaining build output in '$($target.Path)'. $($_.Exception.Message)")
            Write-Warning $skipped[-1]
        }
    }
    foreach ($volume in $computeVolumes) {
        $root = Resolve-ComputeStorageRoot $volume.VolumeId
        if ($root -ine $volume.Root -or (Test-Path -LiteralPath $root)) { throw 'Registered Compute storage still exists or moved. Preview again.' }
        Remove-Item -LiteralPath $volume.Registration -ErrorAction Stop
    }
    if ($skipped.Count -or $retainedBuildPaths.Count) {
        Write-Warning 'Partial reset. Review the skipped resources above and run a fresh preview to see what remains.'
    } else {
        Write-Host 'Reset complete. Rebuild/relaunch C-Sweet and enroll fresh local execution services. See local-reset.md for excluded stores.'
    }
}

# Dot-sourcing exposes the functions for isolated fixture tests without running a reset.
if ($MyInvocation.InvocationName -ne '.') { Invoke-CSweetLocalReset @PSBoundParameters }
