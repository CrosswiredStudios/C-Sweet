# Windows build artifacts

The **Windows build** GitHub Actions workflow builds a Windows x64 ZIP of C-Sweet
Headquarters. Release engineering can turn its staging directory into a per-machine
MSI and chain that MSI with an independently signed Windows Office package.

## Create and download a build

1. Merge `.github/workflows/windows-build.yml` into the default branch.
2. Open **Actions > Windows build > Run workflow**, select a branch and optionally
   enter a version such as `0.1.0-preview.1`.
3. Download the `csweet-win-x64-...` artifact from the completed run. It contains
   `csweet-<version>-win-x64.zip` and a SHA-256 checksum file.

Pushing a `vMAJOR.MINOR.PATCH` tag (optionally with a prerelease suffix) also builds
that version. Manual runs without a version use `0.0.0-ci.<run number>`.
The workflow stores artifacts for 14 days; it does not publish a GitHub Release.
Pull requests changing the packaging workflow or scripts also validate the build.

The script can be run locally with PowerShell 7, Git, the SDK from `global.json`,
and network access:

```powershell
./scripts/release/Build-WindowsDistribution.ps1 -Version 0.1.0-preview.1
```

Output is under `artifacts/windows`. Each invocation uses fresh staging files;
an existing ZIP with the same version is never overwritten.

## Contents and runtime requirements

| Directory | Contents |
|---|---|
| `CSweet.Api` | Application API executable |
| `CSweet.AgentHost` | Agent policy and broker executable |
| `CSweet.WorkerHost` | Background work executable |
| `CSweet.ExecutionGateway` | Office connection gateway executable |
| `CSweet.Migrator` | Database migration executable |
| `CSweet.GitHost` | Source storage service executable |
| `CSweet.SourceControlProvisionerHost` | Source provisioning service executable |
| `web` | Published Blazor WebAssembly frontend |

The backend executables include the .NET runtime, so the target machine does not
need the .NET SDK, Git checkout, or sibling source repositories to load them.
Keep each executable with its accompanying files. This package excludes the
development Aspire AppHost, the MAUI client, and separately installed Office and
Compute providers.

Running the complete system still requires deployment configuration:

- PostgreSQL and a `ConnectionStrings__csweet` connection string for database consumers.
- Git on the source-storage service host for the GitHost and workspace snapshot operations.
- Run the Migrator successfully before starting database-dependent services.
- Configure internal service addresses, shared authentication keys, persistent data
  locations, gateway TLS certificates, and the public URLs appropriate to the host.
- Serve `web` through a static web server with SPA fallback and an API reverse proxy,
  or configure the frontend's `CSweet:ApiBaseUrl` and the corresponding API origin policy.
- Install and enroll Office separately to enable untrusted agent execution.

The development wiring lives in `src/CSweet.AppHost/Program.cs`. An installed API
serves the packaged web client on the API origin. Each of the six long-running programs
uses its own non-administrator Windows virtual service account. The installer also
starts `CSweet.Migrator` on demand under its own account to prepare PostgreSQL before
the other services start.

## Per-machine installer

Use WiX 4 with its matching Bal extension and the Windows SDK signing tools.
Run `New-HeadquartersMsi.ps1` on the directory containing `build-info.json`.
Sign the resulting MSI. Place the Office MSI beside all its original signed cabinets.

```powershell
./scripts/release/New-HeadquartersMsi.ps1 -DistributionRoot $distribution -ProductVersion $version -OutputPath $hqMsi
signtool sign /s My /sha1 $publisher /fd SHA256 /tr $timestampUrl /td SHA256 $hqMsi
./scripts/release/New-CombinedWindowsInstaller.ps1 -HeadquartersMsi $hqMsi -OfficeMsi $officeMsi `
    -OutputDirectory $layout -ProductVersion $version -CertificateThumbprint $publisher
```

Distribute the complete layout. The signed `C-Sweet-Setup.exe` contains the Headquarters
MSI and identifies every external Office payload by hash. The cached Burn engine also
carries a signature. A different Office publisher can be selected with
`-OfficeCertificateThumbprint`. For local tests, pass `-LocalTestSignatureVerifier`
with the path to `osslsigncode` to the Office MSI and bundle build scripts. They
verify the artifact digest and signer against the specific self-signed certificate.
The test bundle has a distinct name and upgrade code. Keep its signing key out of the layout.

Before installation on a provisioned machine, provide an administrator-controlled
`%ProgramFiles%\CSweet\Provisioning` directory containing one JSON settings file named
after each service and the Migrator, for example `CSweet.Api.json`. Restrict secret
files to SYSTEM and Administrators when creating them. Setup grants each virtual
account read access to its own settings. Supply a PostgreSQL connection available
before sign-in, service URLs, storage directories with appropriate service access,
gateway TLS and its assignment-signing key. For combined enrollment, `office.json`
must contain the gateway HTTPS `controlPlaneUrl`, its lowercase
`controlPlaneCertificateSha256`, and positive integer `allocatableCpuCount`,
`allocatableMemoryMb`, `allocatableDiskMb` and `maximumConcurrentWorkloads`.
For a single-machine MSI install, setup generates separate random keys for source-control
services and the agent workspace broker. GitHost listens on loopback port 56173 and
SourceControlProvisionerHost on 56172 by default. AgentHost can discover the API broker
from a single loopback API endpoint in the API profile. For multiple endpoints or
distributed services, supply the internal addresses and matching credentials in the
participating service profiles. Explicit settings take precedence. Repair and upgrade
reuse the keys in the administrator-only `local-service-keys.json`. Include this file
in the same protected backup as the service profiles.

The Migrator issues a normal one-use enrollment through Headquarters. The Office
installer consumes it from protected machine storage. Headquarters automatically approves
that enrollment when the local Office passes provider qualification. Remote enrollment
continues through the usual approval flow. See the [Windows Office compute setup](../implementation/unattended-machine-operations/07-windows-compute.md)
for the workspace reservation and the allocation available to agent and build VMs.

With `CSweet:ExecutionFleet:PublicLaunchEnabled` off, a private combined install
can place new work on the Office bound to its one-use enrollment. Setup records
the enrollment ID in `combined-office-placement.json` and grants read access to
the API, AgentHost, WorkerHost and ExecutionGateway service accounts. Headquarters
requires an approved enrollment, current Office identity and heartbeat, the pinned
Hyper-V images and certification suite, and available resources for the work.

Give owners a trusted HTTPS address for the Headquarters API. Production uses secure
session and antiforgery cookies for Office approval, repair and upgrade. When using
pinned guest images, set `CSweet:AgentRuntime:BuilderGuestImageDigest`,
`CSweet:AgentRuntime:RuntimeGuestImageDigest` and
`CSweet:AgentRuntime:RequiredCertificationSuiteVersion` to the values for the
certified Office images deployed on this machine.

On a combined install, Headquarters creates an Office identity issuer in the local
machine's Personal certificate store. Its non-exportable signing key is readable by
the API and Execution Gateway service accounts. Its thumbprint is retained in
`%ProgramFiles%\CSweet\Provisioning\office-issuer.json` for subsequent starts.
This issuer signs Office client certificates. The installer publisher and the
gateway HTTPS certificate have separate keys. For a deployment spanning
Headquarters machines, provision the same `CSweet:ExecutionNodeCertificates:AuthorityPfxPath`
and password in the protected API and gateway profiles before installation.

## Build dependencies and verification

`Build-WindowsDistribution.ps1` publishes explicit projects rather than the whole
solution, avoiding MAUI workloads and development orchestration. All optional
sibling project references are disabled. Published dependencies use the versions
in `Directory.Packages.props`.

The list in `scripts/release/build-dependencies.json` pins Isolation.Security
before Office.Contracts and WorkManagement.Contracts before Agent.SDK.
This lets both release builds restore the exact versions while NuGet indexes new packages.
The script checks out those exact commits, packs them into a temporary feed, checks
their package identities and versions, and consumes the packages. Update the pinned
revisions and versions together with their central package pins. No
floating branch builds or developer-local dependency packages are used by CI.

The build fails on restore/publish errors or missing executable, runtime, or frontend
files. `build-info.json` records the application version, source commit, SDK and
dependency commits. The ZIP checksum detects download corruption; it is not a code
signature. Compilation and package-content checks do not establish successful
installation or end-to-end startup.
