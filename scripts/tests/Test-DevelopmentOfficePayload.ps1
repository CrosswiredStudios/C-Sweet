param([switch]$LiveGateway)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../../src/CSweet.Api/Setup/Start-CSweetDevelopmentOfficeSetup.ps1'
$tokens = $null; $parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
# Execute just the real guard and its read helper; never run enrollment or host setup.
foreach ($name in @('Get-OptionalObjectProperty', 'Assert-DevelopmentOfficePayload')) {
    $definition = $ast.Find({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }.GetNewClosure(), $true)
    Invoke-Expression $definition.Extent.Text
}
foreach ($suite in @('csweet-hardware-vm-smoke-v16', 'csweet-hardware-vm-smoke-v16-ipv4')) {
    Assert-DevelopmentOfficePayload ([pscustomobject]@{ brokerProtocolVersion = '1.1'; certificationSuiteVersion = $suite })
}
foreach ($payload in @(
    [pscustomobject]@{ officeVersion = '0.9.0'; brokerProtocolVersion = '1.0'; certificationSuiteVersion = 'csweet-hardware-vm-smoke-v14' },
    [pscustomobject]@{ brokerProtocolVersion = '1.0'; certificationSuiteVersion = 'csweet-hardware-vm-smoke-v16' },
    [pscustomobject]@{ brokerProtocolVersion = '1.1'; certificationSuiteVersion = 'csweet-hardware-vm-smoke-v15' },
    [pscustomobject]@{ brokerProtocolVersion = '1.1'; certificationSuiteVersion = 'csweet-hardware-vm-smoke-v14' },
    [pscustomobject]@{}
)) {
    $rejected = $false
    try { Assert-DevelopmentOfficePayload $payload } catch { $rejected = $true }
    if (-not $rejected) { throw 'Invalid development payload was admitted.' }
}
Write-Output 'Installer syntax and seven development payload cases passed.'

# Exercise the launcher's actual compute-plan invocation with the two distinct gateway origins used by AppHost.
foreach ($name in @('Invoke-CSweetPinnedRestMethod', 'Request-CSweetOfficeComputePlan')) {
    $definition = $ast.Find({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }.GetNewClosure(), $true)
    Invoke-Expression $definition.Extent.Text
}
$assignment = $ast.Find({ param($node)
    $node -is [Management.Automation.Language.AssignmentStatementAst] -and $node.Left.Extent.Text -ceq '$plan'
}, $true)
$origin = 'http://localhost:47083'
$originUri = [uri]$origin
$redemption = [pscustomobject]@{ controlPlaneUrl = 'https://localhost:47082' }
if ($LiveGateway) {
    # Run in a fresh Windows PowerShell process, like the elevated installer. A pooled
    # TLS connection could skip the certificate callback. Never send a real receipt.
    if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Use powershell.exe -NoProfile -File for the live gateway check.' }
    $path = Join-Path $env:LOCALAPPDATA 'CSweet\development-execution-gateway.pfx'
    $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
        $path, [string]::Empty, [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $controlPlaneCertificateSha256 = [BitConverter]::ToString($sha.ComputeHash($certificate.RawData)).Replace('-', '') }
    finally { $sha.Dispose(); $certificate.Dispose() }
    $computeRequest = '{}'
    try {
        Invoke-Expression $assignment.Extent.Text
        throw 'The gateway accepted an empty Office setup request.'
    } catch {
        if ($_.Exception.Message -ne 'Office request /api/offices/local-sessions/compute-plan returned HTTP 401.') { throw }
    }
    Write-Output 'Live gateway matched the AppHost pin and rejected the empty receipt.'
}
$controlPlaneCertificateSha256 = 'a' * 64
$computeRequest = '{"setupReceipt":"fixture"}'
$script:requests = 0
function Invoke-RestMethod {
    param($Method, [uri]$Uri, $ContentType, $Body, $TimeoutSec, [switch]$UseBasicParsing, $MaximumRedirection)
    $script:requests++
    if ($Uri.AbsoluteUri -cne 'https://localhost:47082/api/offices/local-sessions/compute-plan' -or
        $Method -ne 'Post' -or $Body -cne $computeRequest -or $MaximumRedirection -ne 0 -or
        $expectedCertificateSha256 -cne $controlPlaneCertificateSha256 -or
        $null -eq [Net.ServicePointManager]::ServerCertificateValidationCallback) { throw 'Unexpected compute reservation request.' }
    [pscustomobject]@{ enabled = $true }
}
Invoke-Expression $assignment.Extent.Text
if (-not $plan.enabled -or $script:requests -ne 1) { throw 'The authorized compute plan was lost.' }
$redemption.controlPlaneUrl = $origin
$rejected = $false
try { Invoke-Expression $assignment.Extent.Text } catch { $rejected = $true }
if (-not $rejected -or $script:requests -ne 1) { throw 'The launcher attempted an insecure compute reservation.' }
Write-Output 'HTTPS compute reservation and plaintext rejection passed.'
