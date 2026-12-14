# Local agent catalog

By default, the API uses the GitHub repositories registered in
`src/CSweet.Api/first-party-agents.json` for first-party listings, including in Development.
Marketplace cards show the source alongside any installation status.

For local source testing only, set `CSweet:AgentCatalog:LocalDirectoryEnabled` to `true` before
starting the API. The API resolves `CSweet:AgentCatalog:LocalDirectoryPath` (default `Plugins/Agents`)
relative to its content root, normally `src/CSweet.Api/Plugins/Agents` in a checkout.
An absolute path selects a different directory. Local copies appear separately from GitHub
listings even when they share an agent ID. Only `kind: "agent"` manifests are listed.
Provider plugins (`remote-mcp`, `connector`) are installed by immutable repository import instead.
`src/CSweet.Api/Plugins/**` is excluded from the host build, so clones placed there do not compile into the API.

## Populate the Development catalog

From the repository root in PowerShell 7, point `Add-LocalCatalogAgents.ps1` at the trusted
parent directories of your first-party Git checkouts. The default is the parent of this repository.

```powershell
$roots = @('..', 'D:\Repositories')
./scripts/Add-LocalCatalogAgents.ps1 -RepositoryRoot $roots -WhatIf
./scripts/Add-LocalCatalogAgents.ps1 -RepositoryRoot $roots

$env:CSWEET_TEST_LOCAL_CATALOG = (Resolve-Path src/CSweet.Api).Path
dotnet test tests/CSweet.UnitTests -c Release --filter FullyQualifiedName~LocalDirectory_DiscoversEveryFirstPartyAgent
```

The script matches repository names and manifest IDs against `src/CSweet.Api/first-party-agents.json`.
The nine Finance specialists follow the same process as the other first-party agents.
Use their individual `CSweet.Agent.Finance.*` checkouts for local source testing.
It adds a snapshot of selected working-tree sources and resources, including new, unignored source
files. Review local changes first. It skips existing IDs, warns about different versions and missing
repositories, and never updates an installed agent. Snapshots are ignored by Git and do not follow
future edits. For ongoing development, use a checkout directly in the catalog folder instead.
The optional test uses `LocalDirectoryAgentCatalogProvider` to check discovery and archive the two
Finance agents without installing them.

## Add an individual checkout

Place each locally developed agent in its own immediate child folder:

```text
Plugins/
  Agents/
    MyAgent/
      csweet-plugin.json
      src/
        MyAgent/
          MyAgent.csproj
```

The application reads `csweet-plugin.json` and validates the declared runtime project when the
catalog starts or refreshes. Discovery never builds or executes the source. Installing or hiring a
local agent creates an immutable source snapshot and still requires manifest, grant, and owner
approval.

Every `kind: "agent"` manifest must be self-describing for hiring and marketplace discovery:

```json
"catalog": {
  "category": "Product",
  "role": { "key": "product-manager", "name": "Product Manager" },
  "license": { "spdxId": "MIT", "url": "https://example.com/license" },
  "iconUrls": ["https://example.com/product-manager.png"],
  "roleAliases": ["Software Product Manager", "Software PM"],
  "keywords": ["product strategy", "roadmap"]
}
```

The role key is a stable lowercase kebab-case identifier. The role name is the generic job title;
the plugin's top-level `name` remains free to be branded or specialized. License values use SPDX
identifiers or expressions, and icon URLs must use HTTPS.

Executable entries must use manifest v2 and SDK 1.0. The SDK owns the private MCP session and
durable work protocol; agent code implements only callbacks and typed platform calls. See the
[runtime architecture](../../Documentation/Architecture/MCP_AGENT_RUNTIME.md), [migration
guide](../../Documentation/Implementation/MCP_ONLY_AGENT_MIGRATION.md), and [threat
model](../../Documentation/Security/AGENT_RUNTIME_THREAT_MODEL.md).

The catalog ignores `.git`, `.vs`, `bin`, `obj`, `.env`, `*.user`, and `secrets.json`. Symbolic
links, reparse points, parent traversal, oversized sources, and runtime projects outside the agent
folder are rejected.

Override the folder with `CSweet:AgentCatalog:LocalDirectoryPath` or the corresponding
`CSweet__AgentCatalog__LocalDirectoryPath` environment variable.

The bundled first-party listings and the Development directory have separate source identities.
Choose the local source to review a snapshot before its upstream repository is available.
