#Requires -Version 5.1
#Requires -RunAsAdministrator
# Windows provisioning for a new ring only. Never move, replace or re-ACL an existing ring.
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$ServiceAccount,
    [string]$KeyDirectory = "$env:ProgramData\CSweet\AffairsKeys",
    [ValidateRange(1,65535)][int]$ClamPort = 3310
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or $KeyDirectory -notmatch '^[A-Za-z]:\\') {
    throw 'Specify an absolute Windows local path on a trusted volume.'
}
$directory = [System.IO.Path]::GetFullPath($KeyDirectory)
if (Test-Path -LiteralPath $directory) { throw 'Directory exists. Verify the existing ring and its permissions manually.' }
$identity = [System.Security.Principal.NTAccount]::new($ServiceAccount)
$sid = $identity.Translate([System.Security.Principal.SecurityIdentifier])
$acl = [System.Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
foreach ($principal in @([System.Security.Principal.SecurityIdentifier]::new('S-1-5-18'),
                          [System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'), $sid)) {
    $rights = if ($principal -eq $sid) { 'Modify' } else { 'FullControl' }
    $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
        $principal, $rights, 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
}
if ($PSCmdlet.ShouldProcess($directory, "Create private Business Affairs key directory for $ServiceAccount")) {
    $info = [System.IO.DirectoryInfo]::new($directory)
    if ($PSVersionTable.PSEdition -eq 'Core') {
        [System.IO.FileSystemAclExtensions]::Create($info, $acl)
    } else {
        $info.Create($acl)
    }
    $actual = Get-Acl -LiteralPath $directory
    if (!$actual.AreAccessRulesProtected -or
        $actual.GetSecurityDescriptorSddlForm('Access') -ne $acl.GetSecurityDescriptorSddlForm('Access')) {
        throw 'Check the directory ACL before configuring the API.'
    }
    Write-Output 'Merge these values into the API configuration after configuring clamd on loopback.'
    @{ CSweet = @{ BusinessAffairs = @{ KeyDirectory = $directory; ClamPort = $ClamPort } } } | ConvertTo-Json -Depth 4
    Write-Output 'Restart the API, then verify both checks under /settings/business-affairs.'
}
