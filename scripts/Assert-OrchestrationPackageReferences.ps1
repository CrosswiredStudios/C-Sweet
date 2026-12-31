# A consumer can have the right assembly version while a referenced host
# was built against sibling source. Inspect each component's own manifest.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$seen = @{}
$projects = @()
foreach ($file in Get-ChildItem -LiteralPath $Directory -File -Filter '*.deps.json') {
    $manifest = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -AsHashtable
    foreach ($key in $manifest.libraries.Keys) {
        $name = $key.Split('/')[0]
        if ($name -notin 'CSweet.Agent.SDK','CSweet.Agent.Testing','CSweet.WorkManagement.Contracts') { continue }
        if ($manifest.libraries[$key].type -ne 'package') { $projects += "$($file.Name) ($key)" }
        $seen[$name] = $true
    }
}
if ($projects.Count) { throw "Rebuild with sibling references disabled. Check $($projects -join ', ')" }
if ($seen.Count -ne 3) { throw "Missing SDK, Testing or Work Management dependency metadata in $Directory" }
