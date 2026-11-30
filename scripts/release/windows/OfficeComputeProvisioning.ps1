function Test-OfficeComputeBudget($Deployment, $Reservation) {
    foreach ($pair in @(@('cpuCount', 'allocatableCpuCount', 2, 1), @('memoryMiB', 'allocatableMemoryMb', 2048, 128),
                        @('diskMiB', 'allocatableDiskMb', 20480, 64), @('maximumEnvironments', 'maximumConcurrentWorkloads', 1, 1))) {
        $reserved = if ($null -eq $Reservation) { $pair[2] } else { $Reservation.($pair[0]) }
        $total = $Deployment.($pair[1])
        if (($reserved -isnot [int] -and $reserved -isnot [long]) -or $reserved -lt $pair[2] -or
            ($total -isnot [int] -and $total -isnot [long]) -or $total -gt [int]::MaxValue -or $reserved -gt ($total - $pair[3])) { return $false }
    }
    return $true
}

function Get-CombinedOfficeComputeSettings($Deployment, $Release) {
    $custom = $Deployment.PSObject.Properties['compute']
    if ($custom -and $custom.Value.enabled -isnot [bool]) { throw 'Invalid Office compute enablement.' }
    if ($custom -and !$custom.Value.enabled) { return }
    $business = [guid]::Empty
    if ($custom -and $custom.Value.PSObject.Properties['organizationId'] -and
        ![guid]::TryParseExact([string]$custom.Value.organizationId, 'D', [ref]$business)) { throw 'Invalid Office compute business.' }
    if ($Release.imageDigest -cnotmatch '^sha256:[0-9a-f]{64}$' -or $Release.features -isnot [array] -or
        $Release.features -cnotcontains 'docker' -or $Release.features.Count -gt 64 -or
        @($Release.features | Where-Object { $_ -isnot [string] -or $_ -cnotmatch '^[a-z0-9][a-z0-9._-]{0,63}$' }).Count) { throw 'Invalid installed compute image catalog.' }
    $policy = if ($custom) {
        $custom.Value | Select-Object enabled,maximumEnvironments,cpuCount,memoryMiB,diskMiB,@{Name='organizationId';Expression={$business.ToString('D')}}
    } else {
        if (!(Test-OfficeComputeBudget $Deployment $null)) { return }
        $cpu = [Math]::Max(2, [int][Math]::Floor($Deployment.allocatableCpuCount / 2))
        [pscustomobject]@{
            enabled = $true
            organizationId = $business.ToString('D')
            maximumEnvironments = [Math]::Min($cpu, $Deployment.maximumConcurrentWorkloads - 1)
            cpuCount = $cpu
            memoryMiB = [Math]::Max(2048, [int][Math]::Floor($Deployment.allocatableMemoryMb / 2))
            diskMiB = [Math]::Max(20480, [int][Math]::Floor($Deployment.allocatableDiskMb / 2))
        }
    }
    if (!(Test-OfficeComputeBudget $Deployment $policy)) {
        if ($custom) { throw 'The Office allocation cannot cover the requested compute reservation.' }
        return
    }
    return @{ reservation=$policy; CSweet=@{ OfficeCompute=@{ CombinedInstallImage=@{
        OrganizationId=$business.ToString('D'); ImageDigest=$Release.imageDigest; Features=@($Release.features)
    } } } }
}
