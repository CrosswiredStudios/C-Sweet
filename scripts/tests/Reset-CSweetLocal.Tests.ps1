# Run with: Invoke-Pester ./scripts/tests/Reset-CSweetLocal.Tests.ps1 -EnableExit
. (Join-Path $PSScriptRoot '..\Reset-CSweetLocal.ps1')

# Pester 3's Should Throw does not reliably observe exceptions on PowerShell 7.
function Assert-ResetThrows([scriptblock] $Action) {
    $caught = $false
    try { & $Action | Out-Null } catch { $caught = $true }
    $caught | Should Be $true
}

# Stubs let the VM planner be tested without a Hyper-V host or administrator token.
function Get-VM { param($Id) throw 'Unexpected VM inventory in isolated test' }
function Stop-VM { param($VM, [switch]$TurnOff, [switch]$Force, [switch]$Confirm) throw 'Unexpected VM stop' }
function Remove-VM { param($VM, [switch]$Force, [switch]$Confirm) throw 'Unexpected VM removal' }
function Get-VMHardDiskDrive { param([Parameter(ValueFromPipeline)] $VM) process { foreach ($path in $VM.Disks) { [pscustomobject]@{ Path = $path } } } }
function Get-VMDvdDrive { param([Parameter(ValueFromPipeline)] $VM) process { foreach ($path in $VM.Dvds) { [pscustomobject]@{ Path = $path } } } }
function Get-VMSnapshot { param([Parameter(ValueFromPipeline)] $VM) process {} }
function Get-VHD { param($Path) [pscustomobject]@{ ParentPath = ''; Attached = $false } }
function docker { param([Parameter(ValueFromRemainingArguments)] $Arguments) throw 'Unexpected Docker call in isolated test' }
function New-TestVm([string] $Path, [string[]] $Disks, [string[]] $Dvds = @()) {
    [pscustomobject]@{ Name = 'fixture'; Id = [guid]::NewGuid(); State = 'Off'; Path = $Path;
        ConfigurationLocation = $Path; SnapshotFileLocation = $Path; SmartPagingFilePath = $Path; Disks = $Disks; Dvds = $Dvds }
}

Describe 'Local reset filesystem boundaries' {
    It 'requires full drive or UNC paths on both PowerShell editions' {
        foreach ($path in @('', 'relative', 'C:relative', '\current-drive', '\\server', '\\?\C:\CSweet', '\\.\C:\CSweet')) {
            Test-CSweetResetAbsolutePath $path | Should Be $false
        }
        foreach ($path in @('C:\CSweet', 'C:/CSweet', '\\server\share\CSweet')) {
            Test-CSweetResetAbsolutePath $path | Should Be $true
        }
        Test-CSweetResetWithin '\\server\share\CSweet\disk.vhdx' '\\server\share\CSweet' | Should Be $true
        Test-CSweetResetWithin '\\server\share\CSweet-old\disk.vhdx' '\\server\share\CSweet' | Should Be $false
    }
    It 'rejects sibling-prefix matches, relative paths, traversal and disk roots' {
        Test-CSweetResetWithin 'C:\CSweet-old\disk.vhdx' 'C:\CSweet' | Should Be $false
        Test-CSweetResetWithin 'relative\disk.vhdx' 'C:\CSweet' | Should Be $false
        Test-CSweetResetWithin 'C:\CSweet\..\other' 'C:\CSweet' | Should Be $false
        Assert-ResetThrows { Assert-CSweetResetPath 'C:\' 'C:\' }
        Test-CSweetResetWithin 'C:\CSweet\workloads\disk.vhdx' 'C:\CSweet' | Should Be $true
    }
    It 'rejects junctions before descending into their targets' {
        $root = Join-Path $TestDrive 'links'
        $outside = Join-Path $TestDrive 'outside'
        New-Item -ItemType Directory -Path $root, $outside | Out-Null
        $link = Join-Path $root 'redirect'
        New-Item -ItemType Junction -Path $link -Target $outside | Out-Null
        try {
            Assert-ResetThrows { Assert-CSweetResetPath (Join-Path $link 'child') $root }
            Assert-ResetThrows { Get-CSweetResetTree $root }
            Assert-ResetThrows { Get-CSweetResetTree $root -BuildOutput }
        } finally { [IO.Directory]::Delete($link) }
    }
    It 'inventories an internal build junction as one leaf and removes it even after its destination is gone' {
        $root = Join-Path $TestDrive 'aspire-output'
        $version = Join-Path $root 'versions'
        New-Item -ItemType Directory -Path $version -Force | Out-Null
        $link = Join-Path $root 'bundle'
        New-Item -ItemType Junction -Path $link -Target $version | Out-Null
        try {
            Set-Content (Join-Path $version 'package.txt') 'package'
            Assert-ResetThrows { Get-CSweetResetTree $root }
            Assert-ResetThrows { Get-CSweetResetTree $link -BuildOutput }
            $tree = @(Get-CSweetResetTree $root -BuildOutput)
            $tree.Count | Should Be 4
            # Exercise the removal order where the junction is already dangling.
            Remove-CSweetResetFilesystemTree (@($tree[0]) + @($tree | Where-Object FullName -eq $link) +
                @($tree | Where-Object { $_.FullName -ne $root -and $_.FullName -ne $link }))
            [IO.Directory]::Exists($root) | Should Be $false
        } finally { if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($link, $false) } }
    }
    It 'removes inventoried build outputs with a read-only file beyond MAX_PATH' {
        $root = Join-Path $TestDrive 'long-build-output'
        $parent = Join-Path $root ('packages-' + ('a' * 120))
        $prefix = '\\?\'
        $file = Join-Path $parent ('FluentDesignTheme-' + ('b' * 120) + '.razor.js')
        $keep = Join-Path $TestDrive 'keep.txt'
        $file.Length | Should BeGreaterThan 260
        [void][IO.Directory]::CreateDirectory($prefix + $parent)
        [IO.File]::WriteAllText($prefix + $file, 'package')
        [IO.File]::SetAttributes($prefix + $file, [IO.FileAttributes]::ReadOnly)
        [IO.File]::WriteAllText($keep, 'outside')
        Assert-CSweetResetPath $root $TestDrive
        Remove-CSweetResetFilesystemTree @(Get-CSweetResetTree $root)
        [IO.Directory]::Exists($root) | Should Be $false
        [IO.File]::ReadAllText($keep) | Should Be 'outside'
    }
    It 'preserves an external file if an inventoried parent becomes a junction' {
        $root = Join-Path $TestDrive 'changed-output'
        $parent = Join-Path $root 'packages'
        $outside = Join-Path $TestDrive 'external-packages'
        New-Item -ItemType Directory -Path $parent, $outside | Out-Null
        Set-Content -LiteralPath (Join-Path $parent 'keep.txt') -Value 'fixture'
        $externalFile = Join-Path $outside 'keep.txt'
        Set-Content -LiteralPath $externalFile -Value 'user data'
        $tree = @(Get-CSweetResetTree $root)
        [IO.File]::Delete((Join-Path $parent 'keep.txt'))
        [IO.Directory]::Delete($parent, $false)
        New-Item -ItemType Junction -Path $parent -Target $outside | Out-Null
        try {
            Assert-ResetThrows { Remove-CSweetResetFilesystemTree $tree }
            (Get-Content -LiteralPath $externalFile) | Should Be 'user data'
        } finally { [IO.Directory]::Delete($parent) }
    }
    It 'selects project outputs without selecting arbitrary bin directories' {
        $repo = Join-Path $TestDrive 'repo'
        New-Item -ItemType Directory -Path "$repo\src\Example\bin", "$repo\src\Example\obj", "$repo\src\UserWork\bin", "$repo\artifacts" -Force | Out-Null
        & git -C $repo init --quiet
        if ($LASTEXITCODE -ne 0) { throw 'Cannot initialize the isolated Git fixture.' }
        Set-Content -LiteralPath "$repo\src\Example\Example.csproj" -Value '<Project />'
        $targets = @(Get-CSweetResetBuildTargets $repo)
        $targets.Count | Should Be 3
        ($targets -contains "$repo\src\UserWork\bin") | Should Be $false
    }
    It 'refuses an artifacts directory containing tracked files' {
        $repo = Join-Path $TestDrive 'tracked-repo'
        New-Item -ItemType Directory -Path "$repo\artifacts" -Force | Out-Null
        & git -C $repo init --quiet
        Set-Content -LiteralPath "$repo\artifacts\keep.txt" -Value 'tracked output'
        & git -C $repo add -- artifacts/keep.txt
        if ($LASTEXITCODE -ne 0) { throw 'Failed to stage test fixture.' }
        Assert-ResetThrows { Assert-CSweetResetBuildUntracked $repo "$repo\artifacts" }
    }
}

Describe 'Development output cleanup' {
    It 'rechecks scratch ownership and removes only a C-Sweet build tree' {
        $root = Join-Path $TestDrive 'scratch'
        foreach ($name in @('csweet-build','csweet-mixed','csweet-empty','other-build')) {
            $dir = [IO.Directory]::CreateDirectory((Join-Path $root "$name\bin"))
            if ($name -ne 'csweet-empty') { [IO.File]::WriteAllText((Join-Path $dir.FullName 'CSweet.Api.dll'), 'fixture') }
        }
        [IO.File]::WriteAllText((Join-Path $root 'csweet-mixed\notes.txt'), 'keep')
        $paths = @(Get-CSweetResetScratchBuildTargets $root)
        $paths.Count | Should Be 1
        $paths[0] | Should Be (Join-Path $root 'csweet-build')
        $target = [pscustomobject]@{ Path=$paths[0]; Boundary=$root; Repository=''; Kind='Scratch build' }
        $patch = Join-Path $target.Path 'bin\pending.patch'
        [IO.File]::WriteAllText($patch, 'new since inventory')
        Assert-ResetThrows { Remove-CSweetResetTarget $target }
        [IO.File]::Delete($patch)
        Remove-CSweetResetTarget $target
        @(Get-CSweetResetScratchBuildTargets $root).Count | Should Be 0
        [IO.File]::Exists((Join-Path $root 'other-build\bin\CSweet.Api.dll')) | Should Be $true
    }
    It 'discovers hidden build leaves and preserves tracked files, nested worktrees and nearby patches' {
        $repo = Join-Path $TestDrive 'repo'
        $paths = @('.tmp\proof\bin','.tmp\proof\publish','.artifacts\analysis\obj',
            '.artifacts\checkout\bin','.tmp\tracked\bin','.tmp\unrelated\bin','.tmp\pub-SoftwareDeveloper')
        foreach ($path in $paths) {
            $dir = [IO.Directory]::CreateDirectory((Join-Path $repo $path))
            [IO.File]::WriteAllText((Join-Path $dir.FullName 'CSweet.Api.dll'), 'fixture')
            if ($path -like '*\obj') { [IO.File]::WriteAllText((Join-Path $dir.FullName 'CSweet.Api.csproj.nuget.g.props'), '') }
            elseif ($path -notlike '*unrelated*') { [IO.File]::WriteAllText((Join-Path $dir.FullName 'CSweet.Api.deps.json'), '{}') }
        }
        & git -C $repo init --quiet
        & git -C $repo add -f -- .tmp/tracked/bin/CSweet.Api.dll
        if ($LASTEXITCODE -ne 0) { throw 'Could not stage fixture' }
        [IO.File]::WriteAllText((Join-Path $repo '.artifacts\checkout\.git'), 'gitdir: elsewhere')
        $patch = Join-Path $repo '.tmp\proof\pending.patch'
        [IO.File]::WriteAllText($patch, 'keep')
        $outputs = @(Get-CSweetResetHiddenBuildTargets $repo)
        $outputs.Count | Should Be 5
        $retained = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($path in $outputs) {
            $target = [pscustomobject]@{ Path=$path; Boundary=$repo; Repository=$repo; Kind='Hidden build output' }
            if ($path -like '*\tracked\bin') { Assert-ResetThrows { Remove-CSweetResetTarget $target $retained } }
            else { Remove-CSweetResetTarget $target $retained }
        }
        [IO.File]::Exists($patch) | Should Be $true
        foreach ($path in $paths[3..5]) { [IO.Directory]::Exists((Join-Path $repo $path)) | Should Be $true }
        foreach ($path in $paths[0,1,2,6]) { [IO.Directory]::Exists((Join-Path $repo $path)) | Should Be $false }
    }
    It 'requires matching Aspire run metadata and exclusive access to the individual stdout file' {
        $repo = Join-Path $TestDrive 'checkout with spaces'
        $run = [IO.Directory]::CreateDirectory((Join-Path $TestDrive 'aspire-dcp12345678.abc')).FullName
        $project = Join-Path $repo 'src\CSweet.AgentHost\CSweet.AgentHost.csproj'
        $cmd = 'C:\Program Files\dotnet\dotnet.exe'
        $records = @(
            @{Cmd=$cmd; Args=@('run','--project',$project)},
            @{Command=('"'+$cmd+'" run --project "'+$project+'" --no-build')},
            @{Cmd=$cmd; Args=@('run','--project',($project.Replace('checkout with spaces','another checkout')))}
        )
        $logs = @()
        foreach ($record in $records) {
            $id = [guid]::NewGuid().ToString()
            $log = Join-Path $run ($id + '_out')
            $metadata = Join-Path $run ('resource-executable-' + $id + '.log')
            [IO.File]::WriteAllText($log, 'output')
            [IO.File]::WriteAllText($metadata, (("time","info","ExecutableReconciler","run",($record | ConvertTo-Json -Compress)) -join [char]9))
            $logs += $log
        }
        $selected = @(Get-CSweetResetAspireLogs $TestDrive $repo)
        $selected.Count | Should Be 2
        foreach ($log in $logs[0..1]) {
            ($log -in $selected) | Should Be $true
            $target = [pscustomobject]@{ Path=$log; Boundary=$TestDrive; Repository=''; Kind='Aspire stdout' }
            $locked = [IO.File]::OpenRead($log)
            try { Assert-ResetThrows { Remove-CSweetResetTarget $target -LogRepository $repo } } finally { $locked.Dispose() }
            Remove-CSweetResetTarget $target -LogRepository $repo
            [IO.File]::Exists($log) | Should Be $false
        }
        [IO.File]::Exists($logs[2]) | Should Be $true
        [IO.Directory]::GetFiles($run,'*.log').Count | Should Be 3
    }
}

Describe 'Local reset VM ownership' {
    It 'ignores unrelated VMs even if named like C-Sweet' {
        $vm = New-TestVm 'C:\Unrelated\VM' @('C:\Unrelated\disk.vhdx')
        $vm.Name = 'csweet-compute-not-ours'
        @(Get-CSweetResetVmPlan @($vm) @('C:\CSweet')).Count | Should Be 0
    }
    It 'selects VMs fully contained in a reset root' {
        $vm = New-TestVm 'C:\CSweet\workload' @('C:\CSweet\workload\os.vhdx')
        @(Get-CSweetResetVmPlan @($vm) @('C:\CSweet')).Count | Should Be 1
    }
    It 'plans a powered-off owned VM with a missing disk and still checks all attachment paths' {
        $disk = Join-Path $TestDrive 'gone\os-diff.vhdx'
        $vm = New-TestVm $TestDrive @($disk)
        Mock Get-VHD { throw 'Cannot inspect VHD' }
        $plan = @(Get-CSweetResetVmPlan @($vm) @($TestDrive))
        $plan.Count | Should Be 1
        $plan[0].Id | Should Be $vm.Id
        @(Get-CSweetResetVmPlan @($vm) @('C:\unrelated')).Count | Should Be 0
        $vm.Dvds = @('C:\external\media.iso')
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm) @($TestDrive) }
    }
    It 'blocks unresolved parent chains, unreadable existing disks and missing disks on running VMs' {
        $disk = Join-Path $TestDrive 'child.vhdx'
        $parent = Join-Path $TestDrive 'missing-base.vhdx'
        Set-Content $disk 'invalid'
        $vm = New-TestVm $TestDrive @($disk)
        Mock Get-VHD { throw 'Invalid disk' }
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm) @($TestDrive) }
        Mock Get-VHD {
            if ($Path -eq (Join-Path $TestDrive 'child.vhdx')) {
                return [pscustomobject]@{ ParentPath = (Join-Path $TestDrive 'missing-base.vhdx') }
            }
            throw 'Missing base image'
        }
        $failure = ''
        try { Get-CSweetResetVmPlan @($vm) @($TestDrive) } catch { $failure = $_.Exception.Message }
        $failure | Should Match 'Missing base image'
        $vm.Disks = @($parent)
        $vm.State = 'Running'
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm) @($TestDrive) }
    }
    It 'blocks a VM outside reset roots using a selected disk' {
        $vm = New-TestVm 'C:\Other\VM' @('C:\CSweet\disk.vhdx')
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm) @('C:\CSweet') }
    }
    It 'blocks an owned VM with an external writable disk' {
        $vm = New-TestVm 'C:\CSweet\workload' @('D:\UserData\disk.vhdx')
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm) @('C:\CSweet') }
    }
    It 'blocks deleting a base image used by an unrelated VM' {
        Mock Get-VHD { if ($Path -eq 'C:\Other\child.vhdx') { [pscustomobject]@{ ParentPath = 'C:\CSweet\base.vhdx' } } else { [pscustomobject]@{ ParentPath = '' } } }
        $vm = New-TestVm 'C:\Other\VM' @('C:\Other\child.vhdx')
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm) @('C:\CSweet') }
    }
    It 'allows retaining an external base image of an owned VM' {
        Mock Get-VHD { if ($Path -eq 'C:\CSweet\child.vhdx') { [pscustomobject]@{ ParentPath = 'C:\Images\base.vhdx' } } else { [pscustomobject]@{ ParentPath = '' } } }
        $vm = New-TestVm 'C:\CSweet\workload' @('C:\CSweet\child.vhdx')
        @(Get-CSweetResetVmPlan @($vm) @('C:\CSweet')).Count | Should Be 1
    }
}

Describe 'Registered Compute storage ownership' {
    It 'accepts only a Windows volume GUID as a registry key' {
        $id = '\\?\Volume{00000000-0000-0000-0000-000000000001}\'
        (Get-ComputeStorageRegistration $id) | Should Be 'HKLM:\SOFTWARE\CSweet\Compute\StorageVolumes\00000000-0000-0000-0000-000000000001'
        Assert-ResetThrows { Get-ComputeStorageRegistration 'D:\Folder' }
        Assert-ResetThrows { Get-ComputeStorageRegistration ($id + '..\other') }
    }
    It 'accepts the installer layout and refuses unexpected files before deletion' {
        $root = Join-Path $TestDrive 'CSweetCompute'
        foreach ($name in 'base','build','prepared',('workloads-' + ('a' * 32) + '-' + ('b' * 32))) {
            New-Item -Type Directory -Path (Join-Path $root $name) -Force | Out-Null
        }
        Assert-CSweetResetComputeRoot $root
        Set-Content (Join-Path $root 'keep.txt') 'unrelated'
        Assert-ResetThrows { Assert-CSweetResetComputeRoot $root }
    }
    It 'discovers the registered volume by identity without creating an installer directory' {
        $guid = '00000000-0000-0000-0000-000000000123'
        $expectedId = '\\?\Volume{' + $guid + '}\'
        $expectedRoot = Join-Path $TestDrive 'missing-compute'
        $registry = 'HKLM:\SOFTWARE\CSweet\Compute\StorageVolumes'
        Mock Test-Path { $true } -ParameterFilter { $LiteralPath -eq $registry }
        Mock Get-ChildItem { [pscustomobject]@{ PSChildName = $guid } } -ParameterFilter { $LiteralPath -eq $registry }
        Mock Resolve-ComputeStorageRoot { $expectedRoot } -ParameterFilter { $VolumeId -eq $expectedId -and !$Create }
        $plan = @(Get-CSweetResetComputeVolumes)
        $plan.Count | Should Be 1
        $plan[0].Root | Should Be $expectedRoot
        $plan[0].Registration | Should Be (Join-Path $registry $guid)
        [IO.Directory]::Exists($expectedRoot) | Should Be $false
    }
}

Describe 'Temporary C-Sweet image-build VMs' {
    BeforeEach {
        Mock Get-VMSnapshot { @() }
        $artifactRoot = Join-Path $TestDrive 'CSweet.Isolation\artifacts'
        $imageRoot = Join-Path $artifactRoot 'linux-images'
        $seed = Join-Path $imageRoot 'image-0123456789abcdef0123456789abcdef\cidata.iso'
        $tempRoot = Join-Path $TestDrive 'temp'
        $vmPath = Join-Path $tempRoot 'hyperv2074192109\csw-c4c1eb8ad3df'
        $disk = Join-Path (Split-Path -Parent $vmPath) 'csw-c4c1eb8ad3df.vhdx'
        New-Item -ItemType Directory -Path (Split-Path -Parent $seed), $vmPath -Force | Out-Null
        Set-Content -LiteralPath $seed -Value 'fixture'
        Set-Content -LiteralPath $disk -Value 'fixture'
        $vm = New-TestVm $vmPath @($disk) @($seed)
        $vm.Name = 'csw-c4c1eb8ad3df'
    }
    It 'includes the exact temporary VM and disk when its C-Sweet build seed is selected' {
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm) @($artifactRoot) }
        $extra = @(Get-CSweetResetImageBuildTargets @($vm) @($artifactRoot) $imageRoot $tempRoot)
        $extra.Count | Should Be 2
        ($extra.Path -contains $vmPath) | Should Be $true
        ($extra.Path -contains $disk) | Should Be $true
        ($extra.Path -contains (Split-Path -Parent $vmPath)) | Should Be $false
        @(Get-CSweetResetVmPlan @($vm) (@($artifactRoot) + $extra.Path)).Count | Should Be 1
    }
    It 'does not include temporary VMs when image artifacts are outside the selected reset' {
        @(Get-CSweetResetImageBuildTargets @($vm) @('C:\unrelated') $imageRoot $tempRoot).Count | Should Be 0
    }
    It 'requires a matching seed rather than trusting the VM name and temp folder' {
        $vm.Dvds = @()
        @(Get-CSweetResetImageBuildTargets @($vm) @($artifactRoot) $imageRoot $tempRoot).Count | Should Be 0
    }
    It 'rejects an unrelated ISO even when stored under selected artifacts' {
        $vm.Dvds = @((Join-Path $imageRoot 'cache\ubuntu.iso'))
        @(Get-CSweetResetImageBuildTargets @($vm) @($artifactRoot) $imageRoot $tempRoot).Count | Should Be 0
    }
    It 'requires the expected disk and refuses snapshots' {
        $vm.Disks = @('D:\user-data.vhdx')
        @(Get-CSweetResetImageBuildTargets @($vm) @($artifactRoot) $imageRoot $tempRoot).Count | Should Be 0
        $vm.Disks = @($disk)
        Mock Get-VMSnapshot { [pscustomobject]@{ Name = 'checkpoint' } }
        @(Get-CSweetResetImageBuildTargets @($vm) @($artifactRoot) $imageRoot $tempRoot).Count | Should Be 0
    }
    It 'continues to block another VM sharing the recognized temporary disk' {
        $extra = @(Get-CSweetResetImageBuildTargets @($vm) @($artifactRoot) $imageRoot $tempRoot)
        $other = New-TestVm (Join-Path $TestDrive 'other-vm') @($disk)
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm, $other) (@($artifactRoot) + $extra.Path) }
    }
    It 'refuses config paths escaping the recognized VM directory' {
        $extra = @(Get-CSweetResetImageBuildTargets @($vm) @($artifactRoot) $imageRoot $tempRoot)
        $vm.SnapshotFileLocation = Join-Path $TestDrive 'unrelated-checkpoints'
        Assert-ResetThrows { Get-CSweetResetVmPlan @($vm) (@($artifactRoot) + $extra.Path) }
    }
    It 'recognizes legacy Linux names and requires the same run ID in the seed path' {
        $legacyName = 'CSweet-Linux-Image-Build-image-0123456789abcdef0123456789abcdef'
        $legacyPath = Join-Path $tempRoot ('hyperv1562693706\' + $legacyName)
        $legacyDisk = $legacyPath + '.vhdx'
        $legacyVm = New-TestVm $legacyPath @($legacyDisk) @($seed)
        $legacyVm.Name = $legacyName
        $extra = @(Get-CSweetResetImageBuildTargets @($legacyVm) @($artifactRoot) $imageRoot $tempRoot)
        $extra.Count | Should Be 2
        @(Get-CSweetResetVmPlan @($legacyVm) (@($artifactRoot) + $extra.Path)).Count | Should Be 1
        $wrongSeed = Join-Path $imageRoot 'image-ffffffffffffffffffffffffffffffff\cidata.iso'
        New-Item -ItemType Directory -Path (Split-Path -Parent $wrongSeed) -Force | Out-Null
        Set-Content -LiteralPath $wrongSeed -Value 'another run'
        $legacyVm.Dvds = @($wrongSeed)
        @(Get-CSweetResetImageBuildTargets @($legacyVm) @($artifactRoot) $imageRoot $tempRoot).Count | Should Be 0
    }
    It 'recognizes historical Office and SatelliteOffice builders only with a matching selected seed' {
        foreach ($repo in @('CSweet.Office', 'CSweet.SatelliteOffice')) {
            $officeRoot = Join-Path $TestDrive ($repo + '\artifacts\windows-test')
            $run = '20260901-123456-abcdef01'
            $officeSeed = Join-Path $officeRoot ($run + '\cidata.iso')
            New-Item -ItemType Directory -Path (Split-Path -Parent $officeSeed) -Force | Out-Null
            Set-Content -LiteralPath $officeSeed -Value 'fixture'
            $name = 'CSweet-Agent-Guest-Image-Build-' + $run
            $path = Join-Path $tempRoot ('hyperv1234\' + $name)
            $officeVm = New-TestVm $path @($path + '.vhdx') @($officeSeed)
            $officeVm.Name = $name
            $extra = @(Get-CSweetResetImageBuildTargets @($officeVm) @($officeRoot) $imageRoot $tempRoot @($officeRoot))
            $extra.Count | Should Be 2
            @(Get-CSweetResetVmPlan @($officeVm) (@($officeRoot) + $extra.Path)).Count | Should Be 1
            @(Get-CSweetResetImageBuildTargets @($officeVm) @($artifactRoot) $imageRoot $tempRoot @($officeRoot)).Count | Should Be 0
            $officeVm.Dvds = @($seed)
            @(Get-CSweetResetImageBuildTargets @($officeVm) @($officeRoot, $artifactRoot) $imageRoot $tempRoot @($officeRoot)).Count | Should Be 0
        }
    }
    It 'reports every VM ownership blocker in one pass without returning a partial plan' {
        $other = New-TestVm (Join-Path $TestDrive 'outside') @($seed.Replace('.iso', '.vhdx'))
        $other.Name = 'unrelated-vm'
        $partialPlan = [Collections.Generic.List[object]]::new()
        $failure = ''
        try { Get-CSweetResetVmPlan @($vm, $other) @($artifactRoot) | ForEach-Object { $partialPlan.Add($_) } }
        catch { $failure = $_.Exception.Message }
        $failure | Should Match '2 blocker'
        $failure | Should Match 'csw-c4c1eb8ad3df'
        $failure | Should Match 'unrelated-vm'
        $partialPlan.Count | Should Be 0
    }
}

Describe 'Retirement task ownership' {
    It 'selects only the exact generated task action beneath the machine root' {
        $root = Join-Path $TestDrive 'machine'
        $business = [guid]::NewGuid().ToString('N')
        $script = Join-Path $root ('ComputeRetirement\' + $business + '\retire.ps1')
        $task = [pscustomobject]@{ TaskName='CSweet.Compute.Retire.' + $business; TaskPath='\'; Actions=@(
            [pscustomobject]@{Execute=(Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe');
                Arguments='-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $script + '"'}) }
        $plan = @(Get-CSweetResetRetirementTaskPlan @($task) $root)
        $plan.Count | Should Be 1
        $plan[0].TaskName | Should Be $task.TaskName
        $task.Actions[0].Arguments += ' -Command arbitrary'
        Assert-ResetThrows { Get-CSweetResetRetirementTaskPlan @($task) $root }
    }
    It 'refuses a reserved name with an unrelated executable' {
        $task = [pscustomobject]@{TaskName='CSweet.Compute.Retire.' + [guid]::NewGuid().ToString('N');TaskPath='\';
            Actions=@([pscustomobject]@{Execute='cmd.exe';Arguments='/c anything'})}
        Assert-ResetThrows { Get-CSweetResetRetirementTaskPlan @($task) (Join-Path $TestDrive 'machine') }
    }
}

Describe 'Local reset execution gates' {
    BeforeEach {
        Mock Test-Path { $LiteralPath -like '*CSweet.AppHost.csproj' }
        Mock Get-CimInstance { @() }
        Mock Test-CSweetResetHyperVAvailable { $false }
        Mock Get-CSweetResetRetirementTasks { @() }
        Mock Get-ItemProperty { $null }
        Mock Test-CSweetResetAdministrator { $true }
        Mock Set-Service { throw 'Mutation reached' }
        Mock Stop-Service { throw 'Mutation reached' }
        Mock Remove-Item { throw 'Mutation reached' }
        Mock Remove-CSweetResetFilesystemTree { throw 'Filesystem mutation reached' }
        Mock Write-Host {}
    }
    It 'does not mutate in the default preview' {
        Invoke-CSweetLocalReset -RepositoryRoot 'C:\fixture'
        Assert-MockCalled Remove-Item -Times 0 -Exactly
        Assert-MockCalled Set-Service -Times 0 -Exactly
        Assert-MockCalled Stop-Service -Times 0 -Exactly
    }
    It 'resolves the default repository from the script location after binding' {
        $expectedProject = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'src\CSweet.AppHost\CSweet.AppHost.csproj'
        Invoke-CSweetLocalReset
        Assert-MockCalled Test-Path -Times 1 -Exactly -ParameterFilter { $LiteralPath -eq $expectedProject }
        Assert-MockCalled Remove-Item -Times 0 -Exactly
    }
    It 'blocks apply when service ownership cannot be verified' {
        Mock Get-CimInstance { throw 'Inventory denied' }
        Assert-ResetThrows { Invoke-CSweetLocalReset -Apply -RepositoryRoot 'C:\fixture' -WarningAction SilentlyContinue }
        Assert-MockCalled Remove-Item -Times 0 -Exactly
        Assert-MockCalled Set-Service -Times 0 -Exactly
    }
    It 'honors WhatIf even when Apply is supplied' {
        Invoke-CSweetLocalReset -Apply -WhatIf -RepositoryRoot 'C:\fixture'
        Assert-MockCalled Remove-Item -Times 0 -Exactly
        Assert-MockCalled Set-Service -Times 0 -Exactly
    }
    It 'does not query Docker unless database reset was requested' {
        Mock docker { throw 'Docker must not be called' }
        Invoke-CSweetLocalReset -RepositoryRoot 'C:\fixture'
        Assert-MockCalled docker -Times 0 -Exactly
    }
    It 'preserves tracked build fixtures without blocking the remaining reset plan' {
        Mock Test-Path { $LiteralPath -like '*CSweet.AppHost.csproj' -or $LiteralPath -in @('C:\fixture\.git', 'C:\fixture\artifacts') }
        Mock Get-ChildItem { @() }
        Mock Get-CSweetResetBuildTargets { 'C:\fixture\artifacts' }
        Mock Assert-CSweetResetPath {}
        Mock Get-CSweetResetTrackedFiles { 'artifacts/keep.txt' }
        Mock Get-CSweetResetTree { throw 'Preserved targets must not be scanned or deleted' }
        Invoke-CSweetLocalReset -IncludeBuildOutputs -Apply -WhatIf -RepositoryRoot 'C:\fixture'
        Assert-MockCalled Get-CSweetResetTree -Times 0 -Exactly
        Assert-MockCalled Remove-Item -Times 0 -Exactly
    }
    It 'skips Docker after detecting a remote context' {
        Mock docker { $global:LASTEXITCODE = 0; '[{"Name":"remote","Endpoints":{"docker":{"Host":"ssh://remote"}}}]' }
        Invoke-CSweetLocalReset -ResetDatabase -Apply -RepositoryRoot 'C:\fixture' -WarningAction SilentlyContinue
        Assert-MockCalled docker -Times 1 -Exactly -Scope It
        Assert-MockCalled Remove-Item -Times 0 -Exactly
        Assert-MockCalled Set-Service -Times 0 -Exactly
    }
    It 'skips Docker after a failed context inventory' {
        Mock docker { $global:LASTEXITCODE = 1; throw 'Docker unavailable' }
        Invoke-CSweetLocalReset -ResetDatabase -Apply -RepositoryRoot 'C:\fixture' -WarningAction SilentlyContinue
        Assert-MockCalled docker -Times 1 -Exactly -Scope It
        Assert-MockCalled Remove-Item -Times 0 -Exactly
        Assert-MockCalled Set-Service -Times 0 -Exactly
    }
    It 'reports an unknown database inventory when the local Docker engine cannot list volumes' {
        Mock docker {
            if ($Arguments[0] -eq 'context') {
                $global:LASTEXITCODE = 0
                '{"Endpoints":{"docker":{"Host":"npipe://./pipe/docker_engine"}}}'
            } else {
                $global:LASTEXITCODE = 1
            }
        }
        Mock Write-Host { $Object }
        $warnings = @()
        $report = @(Invoke-CSweetLocalReset -ResetDatabase -RepositoryRoot 'C:\fixture' -WarningVariable +warnings -WarningAction SilentlyContinue)
        ($report -contains 'Aspire database inventory: unknown') | Should Be $true
        ($warnings -join ' ') | Should Match 'docker volume ls'
        Invoke-CSweetLocalReset -ResetDatabase -Apply -RepositoryRoot 'C:\fixture' -WarningAction SilentlyContinue
        Assert-MockCalled docker -Times 0 -Exactly -ParameterFilter { $Arguments -contains 'rm' }
        Assert-MockCalled Set-Service -Times 0 -Exactly
        Assert-MockCalled Remove-Item -Times 0 -Exactly
    }
}

Describe 'Office storage reset' {
    BeforeEach {
        $originalProgramData = $env:ProgramData
        $env:ProgramData = Join-Path $TestDrive 'ProgramData'
        $checkout = Join-Path $TestDrive 'headquarters'
        $machine = Join-Path $env:ProgramData 'CSweet'
        $setup = Join-Path $machine 'Setup'
        $office = Join-Path $machine 'Office'
        $support = Join-Path $setup 'release-cache\windows-support\package.zip'
        $bundle = Join-Path $setup 'release-cache\windows-x64\package.zip'
        $oldBundle = Join-Path $office 'setup\release-cache\windows-x64\package.zip'
        $uninstaller = Join-Path $TestDrive 'CSweet.Office\scripts\windows\Uninstall-CSweetOffice.ps1'
        foreach ($file in @($support, $oldBundle, $uninstaller)) {
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        }
        [IO.File]::WriteAllText($support, 'support')
        [IO.File]::WriteAllText($oldBundle, 'bundle')
        [IO.File]::WriteAllText((Join-Path $setup 'enrollment.secret'), 'discard')
        [IO.File]::WriteAllText($uninstaller, 'param([switch]$Force,[switch]$Elevated)
            if ([IO.File]::Exists($oldBundle)) { throw "Bundle still in uninstall target" }')
        Mock Test-Path {
            $LiteralPath -eq (Join-Path $checkout 'src\CSweet.AppHost\CSweet.AppHost.csproj') -or
                ((Test-CSweetResetWithin $LiteralPath $TestDrive) -and
                ([IO.Directory]::Exists($LiteralPath) -or [IO.File]::Exists($LiteralPath)))
        }
        Mock Get-CimInstance { @() }
        Mock Get-ItemProperty { $null }
        Mock Get-CSweetResetRetirementTasks { @() }
        Mock Test-CSweetResetHyperVAvailable { $false }
        Mock Test-CSweetResetAdministrator { $true }
        Mock docker { $global:LASTEXITCODE = 0; if ($Arguments -contains 'context') { '[{"Endpoints":{"docker":{"Host":"npipe://fixture"}}}]' } }
        Mock Write-Host {}
    }
    AfterEach { $env:ProgramData = $originalProgramData }

    Context 'Office differencing disks' {
        BeforeEach {
            $baseImage = Join-Path $office 'csweet-compute-guest.vhdx'
            $childImage = Join-Path $office 'workload.vhdx'
            [IO.File]::WriteAllText($baseImage, 'base')
            [IO.File]::WriteAllText($childImage, 'child')
            $resetGuest = New-TestVm $office @($childImage)
            $resetGuest.State = 'Running'
            $fixture = [pscustomobject]@{ Removed = $false; StillAttached = $false; DiskNumber = $null; Uninstalled = $false }
            [IO.File]::WriteAllText($uninstaller, 'param([switch]$Force,[switch]$Elevated)
                $fixture.Uninstalled = $true')
            Mock Test-CSweetResetHyperVAvailable { $true }
            Mock Import-Module {} -ParameterFilter { $Name -eq 'Hyper-V' }
            Mock Get-VM { $resetGuest }
            Mock Stop-VM {}
            Mock Remove-VM { $fixture.Removed = $true }
            Mock Get-VHD {
                if ($Path -eq $childImage) {
                    return [pscustomobject]@{ ParentPath=$baseImage; Attached=(!$fixture.Removed); DiskNumber=$null }
                }
                if ($Path -ne $baseImage) { throw "Unknown disk: $Path" }
                [pscustomobject]@{ ParentPath=''; Attached=(!$fixture.Removed -or $fixture.StillAttached); DiskNumber=$fixture.DiskNumber }
            }
        }
        It 'accepts the active parent and removes the guest before Office uninstall' {
            $warnings = @()
            Invoke-CSweetLocalReset -RepositoryRoot $checkout -WarningVariable +warnings
            $warnings.Count | Should Be 0
            $fixture.Removed | Should Be $false
            Invoke-CSweetLocalReset -RepositoryRoot $checkout -Apply
            Assert-MockCalled Stop-VM -Times 1 -Exactly -Scope It
            Assert-MockCalled Remove-VM -Times 1 -Exactly -Scope It
            $fixture.Uninstalled | Should Be $true
            [IO.File]::Exists($baseImage) | Should Be $false
        }
        It 'blocks a host-mounted parent before changing the guest' {
            $fixture.DiskNumber = 0
            Assert-ResetThrows { Invoke-CSweetLocalReset -RepositoryRoot $checkout -Apply -WarningAction SilentlyContinue }
            Assert-MockCalled Stop-VM -Times 0 -Exactly -Scope It
            $fixture.Removed | Should Be $false
        }
        It 'does not attribute an attachment to an off guest' {
            $resetGuest.State = 'Off'
            Assert-ResetThrows { Invoke-CSweetLocalReset -RepositoryRoot $checkout -Apply -WarningAction SilentlyContinue }
            $fixture.Removed | Should Be $false
        }
        It 'stops before uninstall if the parent remains attached after guest removal' {
            $fixture.StillAttached = $true
            Assert-ResetThrows { Invoke-CSweetLocalReset -RepositoryRoot $checkout -Apply }
            $fixture.Removed | Should Be $true
            $fixture.Uninstalled | Should Be $false
            [IO.File]::Exists($baseImage) | Should Be $true
        }
    }

    It 'keeps both archives across All while clearing the Office root and setup secrets' {
        Invoke-CSweetLocalReset -RepositoryRoot $checkout -All -KeepOfficePayload
        Invoke-CSweetLocalReset -RepositoryRoot $checkout -All -KeepOfficePayload -Apply -WhatIf
        [IO.File]::Exists($oldBundle) | Should Be $true
        [IO.File]::Exists($bundle) | Should Be $false
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($bundle))
        [IO.File]::WriteAllText($bundle, 'previous release')
        Invoke-CSweetLocalReset -RepositoryRoot $checkout -All -KeepOfficePayload -Apply
        [IO.File]::ReadAllText($bundle) | Should Be 'bundle'
        [IO.File]::ReadAllText($support) | Should Be 'support'
        [IO.Directory]::Exists($office) | Should Be $false
        [IO.File]::Exists((Join-Path $setup 'enrollment.secret')) | Should Be $false
        Invoke-CSweetLocalReset -RepositoryRoot $checkout -KeepOfficePayload -Apply
        [IO.File]::ReadAllText($bundle) | Should Be 'bundle'
        Invoke-CSweetLocalReset -RepositoryRoot $checkout -Apply
        [IO.Directory]::Exists($setup) | Should Be $false
    }

    It 'keeps only matching desktop installer and cabinet files from user downloads' {
        $userRoot = Join-Path $TestDrive 'user'
        $downloads = Join-Path $userRoot 'Downloads'
        $version = Join-Path $downloads '1.2.3'
        $null = [IO.Directory]::CreateDirectory($version)
        foreach ($name in @('csweet-office-1.2.3-windows-x64.msi','csweet-office-1.2.3-1.cab','csweet-office-1.2.4-1.cab','installer.part')) {
            [IO.File]::WriteAllText((Join-Path $version $name), $name)
        }
        $target = [pscustomobject]@{ Path=$userRoot; Boundary=$userRoot; Repository=''; Kind='User data' }
        Remove-CSweetResetTarget $target $null @($bundle,$support) $downloads
        @([IO.Directory]::GetFiles($version)).Count | Should Be 2
        [IO.File]::Exists((Join-Path $version 'csweet-office-1.2.3-windows-x64.msi')) | Should Be $true
        [IO.File]::Exists((Join-Path $version 'csweet-office-1.2.3-1.cab')) | Should Be $true
    }

    It 'passes retention through the Office uninstaller for registered storage and clears its sibling files' {
        $alternate = Join-Path $TestDrive 'selected-drive\CSweet\Office\data'
        $alternateBundle = Join-Path $alternate 'setup\release-cache\windows-x64\package.zip'
        $stateFile = Join-Path $alternate 'node-state.json'
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($alternateBundle))
        [IO.File]::WriteAllText($alternateBundle, 'alternate bundle')
        [IO.File]::WriteAllText($stateFile, 'discard')
        $resolver = Join-Path ([IO.Path]::GetDirectoryName($uninstaller)) 'CSweet.OfficeStorage.ps1'
        [IO.File]::WriteAllText($resolver, 'function Resolve-CSweetOfficeStorage([switch]$SkipSpaceCheck) {
            [pscustomobject]@{ InstallRoot=(Join-Path $TestDrive "program"); DataRoot=$alternate }
        }')
        [IO.File]::WriteAllText($uninstaller, 'param([switch]$Force,[switch]$Elevated,[switch]$KeepOfficePayload)
            if (!$KeepOfficePayload) { throw "Missing retention switch" }')
        Mock Test-Path { $true } -ParameterFilter { $LiteralPath -eq 'HKLM:\SOFTWARE\CSweet\Office\Storage' }
        Invoke-CSweetLocalReset -RepositoryRoot $checkout -KeepOfficePayload -Apply
        [IO.File]::ReadAllText($alternateBundle) | Should Be 'alternate bundle'
        [IO.File]::Exists($stateFile) | Should Be $false
    }
}

Describe 'Partial build output cleanup' {
    BeforeEach {
        $fixtureCheckout = Join-Path $TestDrive 'headquarters'
        $output = Join-Path $fixtureCheckout 'artifacts'
        $valid = Join-Path $output 'valid'
        New-Item -Type Directory -Path $valid -Force | Out-Null
        $firstDisk = Join-Path $output 'csweet-agent-guest.vhdx'
        $secondDisk = Join-Path $valid 'csweet-agent-guest.vhdx'
        [IO.File]::WriteAllText($firstDisk, 'runtime fixturealtered')
        [IO.File]::WriteAllText($secondDisk, 'runtime fixture')
        Mock Test-Path {
            $LiteralPath -in @((Join-Path $fixtureCheckout '.git'), (Join-Path $fixtureCheckout 'src\CSweet.AppHost\CSweet.AppHost.csproj')) -or
                ((Test-CSweetResetWithin $LiteralPath $fixtureCheckout) -and [IO.Directory]::Exists($LiteralPath))
        }
        Mock Get-CSweetResetBuildTargets { $output }
        Mock Get-CSweetResetTrackedFiles {}
        Mock Get-CimInstance { @() }
        Mock Test-CSweetResetHyperVAvailable { $true }
        Mock Import-Module {} -ParameterFilter { $Name -eq 'Hyper-V' }
        Mock Get-VM { @() }
        Mock Get-VHD { throw 'Disk unreadable (0x80070570)' }
        Mock Get-CSweetResetRetirementTasks { @() }
        Mock Get-ItemProperty { $null }
        Mock Test-CSweetResetAdministrator { $true }
        Mock Write-Host {}
    }
    It 'removes both generated text fixtures without a VHD query during inventory or deletion' {
        Invoke-CSweetLocalReset -RepositoryRoot $fixtureCheckout -IncludeBuildOutputs -Apply
        [IO.Directory]::Exists($output) | Should Be $false
        Assert-MockCalled Get-VHD -Times 0 -Exactly
    }
    It 'preserves both unreadable disks and clears their eligible siblings' {
        [IO.File]::WriteAllText($firstDisk, 'Runtime fixturealtered')
        [IO.File]::WriteAllText($secondDisk, 'runtime fixturX')
        $warnings = @()
        $log = Join-Path $valid 'build.log'
        [IO.File]::WriteAllText($log, 'generated')
        Invoke-CSweetLocalReset -RepositoryRoot $fixtureCheckout -IncludeBuildOutputs -Apply -WarningVariable +warnings -WarningAction SilentlyContinue
        ($warnings -join ' ') | Should Match 'Partial reset'
        [IO.File]::Exists($log) | Should Be $false
        foreach ($diskPath in @($firstDisk, $secondDisk)) {
            ($warnings -join ' ') | Should Match ([regex]::Escape($diskPath))
            [IO.File]::Exists($diskPath) | Should Be $true
        }
        ($warnings -join ' ') | Should Match '0x80070570'
    }
    It 'keeps a mounted replay disk through preview and apply and removes it on a later detached retry' {
        $guest = Join-Path $output 'prism-breaker-replay\linux-guest'
        $null = New-Item -Type Directory -Path $guest -Force
        $disk = Join-Path $guest 'ext4.vhdx'
        $log = Join-Path $guest 'build.log'
        [IO.File]::WriteAllText($disk, 'fixture disk')
        [IO.File]::WriteAllText($log, 'generated')
        Mock Get-VHD { [pscustomobject]@{ Attached = $true } }
        $warnings = @()
        Invoke-CSweetLocalReset -RepositoryRoot $fixtureCheckout -IncludeBuildOutputs -WarningVariable +warnings -WarningAction SilentlyContinue
        ($warnings -join ' ') | Should Match ([regex]::Escape($disk))
        [IO.File]::Exists($log) | Should Be $true
        Invoke-CSweetLocalReset -RepositoryRoot $fixtureCheckout -IncludeBuildOutputs -Apply -WarningAction SilentlyContinue
        [IO.File]::ReadAllText($disk) | Should Be 'fixture disk'
        [IO.File]::Exists($log) | Should Be $false
        [IO.File]::Exists($firstDisk) | Should Be $false
        Mock Get-VHD { [pscustomobject]@{ Attached = $false } }
        Invoke-CSweetLocalReset -RepositoryRoot $fixtureCheckout -IncludeBuildOutputs -Apply
        [IO.Directory]::Exists($output) | Should Be $false
    }
    It 'retains a build disk first attached during apply' {
        $disk = Join-Path $valid 'late.vhdx'
        [IO.File]::WriteAllText($disk, 'late attachment')
        $checks = [Collections.Generic.List[string]]::new()
        Mock Get-VHD { $checks.Add($Path); [pscustomobject]@{ Attached = $checks.Count -gt 1 } }
        Invoke-CSweetLocalReset -RepositoryRoot $fixtureCheckout -IncludeBuildOutputs -Apply -WarningAction SilentlyContinue
        $checks.Count | Should Be 2
        [IO.File]::ReadAllText($disk) | Should Be 'late attachment'
        [IO.File]::Exists($secondDisk) | Should Be $false
    }
    It 'clears siblings of a locked file even when Docker inventory fails' {
        Mock docker { throw 'Docker unavailable' }
        $log = Join-Path $valid 'locked.log'
        $stream = [IO.File]::Open($log, 'Create', 'Write', 'None')
        try {
            $warnings = @()
            Invoke-CSweetLocalReset -RepositoryRoot $fixtureCheckout -IncludeBuildOutputs -ResetDatabase -Apply -WarningVariable +warnings -WarningAction SilentlyContinue
            [IO.File]::Exists($log) | Should Be $true
            [IO.File]::Exists($firstDisk) | Should Be $false
            [IO.File]::Exists($secondDisk) | Should Be $false
            ($warnings -join ' ') | Should Match ([regex]::Escape($log))
            ($warnings -join ' ') | Should Match 'Skipping database'
            ($warnings -join ' ') | Should Match 'Partial reset'
        } finally { $stream.Dispose() }
    }
    It 'retains an unverified build tree while clearing an independent target' {
        $bin = Join-Path $fixtureCheckout 'src\Example\bin'
        $null = New-Item -Type Directory -Path $bin -Force
        Mock Get-CSweetResetBuildTargets { $output; $bin }
        Mock Get-CSweetResetTrackedFiles { throw 'Git inventory failed' } -ParameterFilter { $Path -eq $output }
        Invoke-CSweetLocalReset -RepositoryRoot $fixtureCheckout -IncludeBuildOutputs -Apply -WarningAction SilentlyContinue
        [IO.File]::Exists($firstDisk) | Should Be $true
        [IO.Directory]::Exists($bin) | Should Be $false
    }
}

Describe 'Compute reset execution' {
    BeforeEach {
        Mock Test-Path { $LiteralPath -like '*CSweet.AppHost.csproj' }
        Mock Get-CimInstance { @() }
        Mock Test-CSweetResetHyperVAvailable { $false }
        Mock Get-CSweetResetRetirementTasks { @() }
        Mock Get-ItemProperty { $null }
        Mock Test-CSweetResetAdministrator { $true }
        Mock Set-Service { throw 'Mutation reached' }
        Mock Stop-Service { throw 'Mutation reached' }
        Mock Remove-Item { throw 'Mutation reached' }
        Mock Remove-CSweetResetFilesystemTree { throw 'Filesystem mutation reached' }
        Mock Write-Host {}
    }
    It 'blocks all mutations when a registered Compute volume is unavailable' {
        Mock Get-CSweetResetComputeVolumes { throw 'registered volume unavailable' }
        Assert-ResetThrows { Invoke-CSweetLocalReset -Apply -RepositoryRoot 'C:\fixture' -WarningAction SilentlyContinue }
        Assert-MockCalled Remove-Item -Times 0 -Exactly
        Assert-MockCalled Set-Service -Times 0 -Exactly
    }
    It 'applies the reset to fixture images and registered storage before clearing the registration' {
        $previousProgramData = $env:ProgramData
        try {
            $env:ProgramData = Join-Path $TestDrive 'ProgramData'
            $images = Join-Path $env:ProgramData 'CSweet\ComputeImages'
            $root = Join-Path $TestDrive 'alternate\CSweetCompute'
            $base = Join-Path $root 'base'
            $keep = Join-Path $TestDrive 'alternate\model-store'
            foreach ($path in @($images, $base, $keep)) {
                New-Item -ItemType Directory -Path $path -Force | Out-Null
                [IO.File]::WriteAllText((Join-Path $path 'fixture.bin'), 'fixture')
            }
            Mock Test-Path {
                $LiteralPath -like '*CSweet.AppHost.csproj' -or
                    ((Test-CSweetResetWithin $LiteralPath $TestDrive) -and [IO.Directory]::Exists($LiteralPath))
            }
            Mock Get-CSweetResetComputeVolumes { [pscustomobject]@{VolumeId='fixture'; Root=$root; Registration='fixture-registration'} }
            Mock Resolve-ComputeStorageRoot { $root }
            Mock Remove-Item {
                $LiteralPath | Should Be 'fixture-registration'
                [IO.Directory]::Exists($root) | Should Be $false
            }
            Mock Remove-CSweetResetFilesystemTree {
                $actual = [IO.Path]::GetFullPath($Tree[0].FullName)
                if ($actual -notin @($root,$images) -or !(Test-CSweetResetWithin $actual $TestDrive)) { throw "Unexpected target: $actual" }
                [IO.Directory]::Delete($actual, $true)
            }
            Invoke-CSweetLocalReset -RepositoryRoot 'C:\fixture' -Apply
            [IO.Directory]::Exists($images) | Should Be $false
            [IO.Directory]::Exists($root) | Should Be $false
            [IO.File]::Exists((Join-Path $keep 'fixture.bin')) | Should Be $true
            Assert-MockCalled Remove-Item -Times 1 -Exactly -ParameterFilter { $LiteralPath -eq 'fixture-registration' }
        } finally { $env:ProgramData = $previousProgramData }
    }
}
