# Windows local reset and disk reclamation

Registered Office storage on another fixed drive is now inventoried by `Reset-CSweetLocal.ps1`
through Office's `Resolve-CSweetOfficeStorage -SkipSpaceCheck`. Its program/data leaves appear in
the preview and use the Office uninstaller. An unreadable or invalid registration blocks reset;
unregistered custom storage remains outside the reset's scope. Compute base images under
`%ProgramData%\CSweet\ComputeImages` and storage on registered Compute volumes are also
included in the default reset. Select `-IncludeBuildOutputs` to include the older image
preparation and builder directories in the development checkouts.

`scripts/Reset-CSweetLocal.ps1` inventories the default Windows development installation
and optionally resets **all local C-Sweet businesses**. It works without the old database.
It is a destructive development reset, not an orphan detector or a retention job for a
live installation. A stopped VM or an old folder is not proof that its contents are unused.

## Why clearing PostgreSQL leaves files behind

`AgentRuntimeStartupCleanupService.CleanupAsync` discovers old workload handles through
`CSweetDbContext.AgentRuntimeInstances`. Deleting the database removes that discovery
source; it does not uninstall Windows services or remove Hyper-V VMs and their disks.
Normal employee/business deletion now uses the durable cleanup flow described in
[business deletion](features/business-deletion.md). Runtime retention retains unconfirmed
provider handles; build-log retention deletes owned files before clearing their locators.
Unknown broker locators, unsafe paths and failed deletions remain recorded for retry.
This does not recover locators lost by manually clearing the database or historical resets.

Other independent stores are established by `AgentRuntimeManagerOptions`,
`DependencyInjection.ResolveAgentRuntimePath`, `InternalGitStorageOptions`,
`CSweet.AppHost/Program.cs`, and `ComputeLocalInstallation.Root` / `ServiceName`.
`scripts/Install-ComputeLocalProvider.ps1` explicitly preserves an installed provider's
identity, journal, images and workloads when reenrolling after database recreation.

## Preview, then reset

Open **Windows PowerShell 5.1 as Administrator** (PowerShell 7 also works), under the same Windows user who develops/runs
C-Sweet. Elevating as another user selects that other user's LocalAppData. Close C-Sweet,
AppHost/Visual Studio debugging, image builders, setup windows and repository builds.
Back up any project repositories or generated work you want to keep.

From the C-Sweet repository:

```powershell
# Preview the complete default development reset; changes nothing.
.\scripts\Reset-CSweetLocal.ps1 -All

# Apply the eligible cleanup after reviewing the preview:
.\scripts\Reset-CSweetLocal.ps1 -All -Apply
```

To reuse the Office download on the next install, preview and apply with the same flag:

```powershell
.\scripts\Reset-CSweetLocal.ps1 -All -KeepOfficePayload
.\scripts\Reset-CSweetLocal.ps1 -All -KeepOfficePayload -Apply
```

`-KeepOfficePayload` works with any reset scope. Preview lists the saved archives.
On the system drive, reset moves an older Office-staged bundle into
`%ProgramData%\CSweet\Setup\release-cache`, replacing the previous cached bundle if present.
On a registered alternate drive, the bundle stays on that drive. Select the same drive
when reinstalling. Setup checks the selected release's size and SHA-256 and downloads
missing or changed parts. Certification and fresh enrollment still run. With user data
selected, reset also keeps the desktop installer's versioned Office MSI and cabinet files
under `%LOCALAPPDATA%\CSweet\Downloads`.

`-All` combines the three optional scopes below. Without `-Apply`, even `-All` is read-only.
`-Apply -WhatIf` also prevents changes. The apply run rebuilds the inventory; it does not
trust an old saved plan. No UAC prompt is launched by the script itself.

| Scope | What is selected |
| --- | --- |
| Default | Known `%ProgramData%\CSweet` runtime, Compute providers, installed Compute base images, retirement records, setup, diagnostics and Office folders. Includes registered Office and Compute storage, user agent archives, snapshots, logs, setup and crash caches, and the associated services, VMs and verified retirement tasks. |
| `-IncludeBuildOutputs` | Repository `artifacts`, project `bin`/`obj`/`TestResults`, root `TestResults`, recognized build outputs under `.artifacts` and `.tmp`, verified `C:\tmp` scratch builds, and C-Sweet Aspire stdout logs. Includes generated Office/Isolation base images and recognized temporary image-build VMs/disks. Repository discovery covers this checkout and sibling `CSweet.*` / `CSweetAgentSdk` Git checkouts. |
| `-IncludeUserData` | The entire current user's `%LOCALAPPDATA%\CSweet`, including internal Git repositories, media, provider secrets, certificates stored as files and enrollment state; repository `.csweet` fallback and `%TEMP%\csweet-git` workspaces |
| `-ResetDatabase` | Exactly the local Docker volume `csweet-aspire-postgres` from `CSweet.AppHost/Program.cs`, plus Postgres containers using it |

For example, if you already reset the database and want to preserve provider secrets and
internal project repositories, preview `-IncludeBuildOutputs`, then use the same switches
with `-Apply`. Treat the retained database as disposable after a runtime reset: old
enrollments and runtime records are no longer usable.

The script stops/disables selected services, removes the owned VM registrations, uses the
sibling Office uninstaller when needed, removes service registrations, optionally removes
the Aspire database, and then deletes selected files. Fresh enrollment is required afterward.
Removed base images and build outputs must be downloaded/generated/built again.
Build cleanup skips entries Windows cannot remove and continues with eligible siblings.
A database failure also allows file cleanup to continue. A **Partial reset** warning means
some requested work remains. Review the reported paths or Docker error, release the
resource if appropriate, and rerun the preview with the same switches.
Service, VM and runtime teardown still stop on ownership or removal failures. Services
may remain disabled if teardown fails after it starts.
Reset removes inventoried files and directories from the leaves up using Windows extended-length
paths. This supports deeply nested package outputs such as the Aspire dashboard.

## Ownership and refusal rules

`Assert-CSweetResetPath` checks resolved absolute path boundaries and refuses reparse
points/junctions in ancestors and at target roots. Inside a generated build output,
`Get-CSweetResetTree` treats a directory junction pointing within that same output as a
single entry. This handles the Aspire CLI's `bundle` junction. Reset unlinks the junction
without enumerating its contents. Other reparse points cause the affected build target
to be skipped or block inventory for runtime targets.
Generated build directories containing Git-tracked files are excluded and printed as
`PRESERVED` (including tracked test fixtures under `TestResults`). Git inspection failures
exclude the affected build output. Reset rechecks Git before deleting each build target.

`Get-CSweetResetHiddenBuildTargets` looks inside `.artifacts` and `.tmp` for individual
`bin`, `obj`, `publish`, `pub-*` and `publish-*` directories. It identifies C-Sweet
compiled output by a matching assembly and dependency manifest, and intermediate output
by generated NuGet project props. It skips nested Git checkouts and `node_modules`.
A project, solution, patch, virtual disk or link inside a candidate disqualifies that tree.

`Get-CSweetResetScratchBuildTargets` recognizes immediate `C:\tmp\csweet-*` directories
containing a `bin` directory, optional `obj` and `publish` directories, and a compiled
C-Sweet assembly. Extra top-level entries disqualify the directory. Reset rechecks both
scratch and hidden build layouts before deletion.

`Get-CSweetResetAspireLogs` matches individual `*_out` files under `%TEMP%\aspire-dcp*`
to their `resource-executable-<guid>.log` records. The record must identify a C-Sweet
project launched from this checkout. Apply rechecks the record and opens the output
exclusively before removal. An open handle preserves the log for a later run.

`Get-CSweetResetVmPlan` checks VM configuration paths, disks, DVDs, snapshots and parent
VHD chains. A VM name alone never establishes ownership. A VM outside the reset roots
using a selected disk/image blocks the reset; an owned VM with external writable storage
also blocks it. An external base image of an owned VM may be retained.

Hyper-V can report an Office base image such as `csweet-compute-guest.vhdx` as attached
when a running guest uses a differencing disk. `Get-CSweetResetVmPlan` follows the current
disks of running and paused VMs through their parent chains. `Assert-CSweetResetDiskAvailable`
allows an attached disk in this plan only when Hyper-V reports no host disk number.
Powered-off VMs and checkpoint-only references cannot explain an attachment. Apply checks
that runtime disks have detached after removing the planned VMs and before Office uninstall.
If an attachment remains, inspect the reported path and rerun the preview after its owner
releases it. Do not force a base image to dismount while a child disk is in use.

In generated build output, reset preserves host-mounted, unexplained and unverifiable disks. It keeps
the directories leading to each disk and clears eligible siblings in the same tree.
For example, a mounted `artifacts\prism-breaker-replay\linux-guest\ext4.vhdx` stays in place.
After its owner releases it, a fresh reset can clear it. An unsafe disk in runtime or
registered storage still blocks teardown.
For a powered-off VM, a directly attached disk confirmed missing from a ready local fixed
drive has no VHD chain to inspect. Its configured path still counts in the ownership
check. An unreadable disk or an unresolved parent of an existing VHD still blocks reset.
In untracked build output, reset recognizes the publisher check's two text fixtures by
their exact contents and `csweet-agent-guest.vhdx` filename. It counts and removes
these as ordinary files. Preview lists the full path of each selected disk whose
attachment status Hyper-V cannot verify.

`Get-CSweetResetImageBuildTargets` handles the temporary Packer layout used by
`../CSweet.Isolation/tools/LinuxImage/CSweet.LinuxImage.psm1` (`New-CSweetLinuxHyperVImage`).
With build outputs selected, it requires a VM under the current user's
`%TEMP%\hyperv<digits>\<vm-name>`, its exact sibling `<vm-name>.vhdx`, no checkpoints,
and an attached existing seed inside selected artifacts. It recognizes these layouts:

- Current `csw-<12 hex>` names with a seed at
  `CSweet.Isolation\artifacts\linux-images\image-<32 hex>\cidata.iso`.
- Legacy `CSweet-Linux-Image-Build-image-<32 hex>` names with that **same run ID** in
  the Isolation seed path (observed in retained local VMs).
- Historical `CSweet-Agent-Guest-Image-Build-<yyyyMMdd-HHmmss>-<8 hex>` names with
  a matching run directory under `CSweet.Office\artifacts\windows-test` or
  `CSweet.SatelliteOffice\artifacts\windows-test`, as used by the older
  `scripts/windows/New-CSweetHyperVTestGuest.ps1` in the SatelliteOffice checkout.

It adds only the VM directory and its disk to the preview,
with the same link checks and measurement as other targets. It never sweeps the entire
temporary Hyper-V folder. All VMs are then checked against the expanded plan, so another
VM sharing this disk still blocks deletion. Close Packer and its Hyper-V plugin before
resetting. Missing seed evidence, custom layouts and external media still require review;
the failure message lists external paths and selected storage references to help diagnose them.
VM planning collects all ownership/inspection failures before stopping, so one preview
reports all VM blockers rather than revealing only the first one on each attempt.

Incomplete VM ownership, service/process inventory or runtime storage checks block apply.
Preview reports skipped resources separately. Its GiB total counts logical file sizes for
selected targets and excludes known retained disks, skipped trees and Docker's allocation.
Windows administrative access is required for protected Compute
folders and Hyper-V. A non-elevated preview is useful but cannot establish a complete plan.

For an MSI-installed Office, first use Windows Installed apps or C-Sweet's Office removal
flow, then preview again. The script refuses to bypass Windows Installer registration.
For development Office installs, it uses
`../CSweet.Office/scripts/windows/Uninstall-CSweetOffice.ps1`; that script owns removal of
Office service privileges, protocol registration, cached artifacts and installed files.

## Explicit exclusions

This script does not reset remote machines, Docker Compose deployments, custom storage
paths, other Windows users, S3 stores, NuGet caches, Docker images/build caches, virtual
switches, Windows certificate-store entries or ASP.NET shared DataProtection keys. It
does not modify repository source, `.git`, user-secrets, `.env` or LLM model stores.
Unknown C-Sweet subdirectories and legacy VMs located outside the selected roots require
separate inspection. These exclusions mean `-All` is all supported default development
scopes, not a machine-wide uninstall of every historical C-Sweet component.

`Initialize-ComputeStorage` records each selected Compute volume under
`HKLM\SOFTWARE\CSweet\Compute\StorageVolumes`. Reset resolves the registered volume
identity and verifies ownership and the expected contents of its `CSweetCompute` directory.
An unavailable registered volume or unexpected entry blocks apply. A drive preference
alone never authorizes deletion. Applied resets remove the volume registration after the
corresponding directory has been removed.

The Docker selection is limited to the named Aspire PostgreSQL volume. The SearXNG
cache can be shared with Compose. It stays in place, as do Docker/WSL model volumes,
Docker Desktop's disk file, and custom bind-mounted database or cache directories.
With `-ResetDatabase` or `-All`, a failed Docker inventory reports **unknown** and skips
database removal. If the script cannot list local Docker volumes, start Docker Desktop if needed
and check that `docker volume ls` works in the same terminal before previewing again.

Docker Compose uses different volumes (`docker-compose.yml`), and deleting files inside
Docker may not immediately shrink Docker Desktop's host VHDX. Do not use a global Docker
prune as a substitute for reviewing C-Sweet's resources.

## Verification

`scripts/tests/Reset-CSweetLocal.Tests.ps1` exercises path/junction containment, project
output discovery, shared VHD protection, incomplete inventory and preview/WhatIf gates.
It also covers Packer's split temporary/artifact layout and rejects incomplete ownership
evidence, unexpected disks, checkpoints and other VMs sharing a temporary build disk.
Run it with Windows PowerShell 5.1 or PowerShell 7 and Pester:

```powershell
Invoke-Pester .\scripts\tests\Reset-CSweetLocal.Tests.ps1 -EnableExit
```

The tests use temporary filesystem fixtures and mocked machine operations. They do not
replace an administrator preview or prove a real destructive reset has completed.
