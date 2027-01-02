# Run with PowerShell 7 after building the Debug tool. No running Headquarters required.
$ErrorActionPreference = 'Stop'
$start = [Diagnostics.ProcessStartInfo]::new('dotnet')
$start.ArgumentList.Add((Join-Path $PSScriptRoot '../tools/CSweet.Operator.Mcp/bin/Debug/net10.0/CSweet.Operator.Mcp.dll'))
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
[void]$start.Environment.Remove('CSWEET_OPERATOR_TOKEN')
$server = [Diagnostics.Process]::Start($start)
function Invoke-OperatorRpc($id, $method, $parameters) {
    $request = @{jsonrpc='2.0'; method=$method; params=$parameters}
    if ($id) { $request.id = $id }
    $server.StandardInput.WriteLine(($request | ConvertTo-Json -Compress -Depth 8))
    if (!$id) { return }
    $line = $server.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(15)).GetAwaiter().GetResult()
    $reply = $line | ConvertFrom-Json
    if ($reply.id -ne $id -or $reply.error) { throw "Unexpected response: $line" }
    return $reply.result
}
try {
    $init = Invoke-OperatorRpc 1 initialize @{protocolVersion='2025-06-18'; capabilities=@{}; clientInfo=@{name='test';version='1'}}
    if (!$init.protocolVersion) { throw 'Initialization failed' }
    Invoke-OperatorRpc $null 'notifications/initialized' @{}
    $tools = (Invoke-OperatorRpc 2 'tools/list' @{}).tools
    if (($tools.name | Sort-Object) -join ',' -ne 'get_api_health,list_projects') { throw 'Unexpected catalog' }
    foreach ($tool in $tools) {
        if (!$tool.annotations.readOnlyHint -or $tool.inputSchema.properties.reader) { throw 'Incorrect tool schema' }
    }
    $reply = Invoke-OperatorRpc 3 'tools/call' @{name='list_projects'; arguments=@{}}
    if (!$reply.isError -or $reply.content[0].text -notmatch 'CSWEET_OPERATOR_TOKEN') { throw 'Expected credential error' }
    'PASS initialization, read-only catalog and credential rejection'
} finally {
    $server.StandardInput.Close()
    if (!$server.WaitForExit(5000)) { $server.Kill() }
    $server.Dispose()
}
