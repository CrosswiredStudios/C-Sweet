# Internal Git hosting

C-Sweet now has an internal repository store behind the existing authenticated GitHost boundary. The implementation is incremental; the complete offline developer workflow is not yet delivered.

## Available

- Business source-control page: create, inspect, rename, change the default branch, archive, restore, and delete unused archived repositories. Browse refs, recent history and files; create and delete branches/tags. Destructive controls require confirmation.
- Business managers/owners administer repositories; active members inspect them. Core resolves business ownership before calling GitHost. Started/completed management operations enter the existing append-only audit ledger.
- New businesses receive an internal Git connection and an empty-repository creation policy without creating a repository. Existing businesses obtain the connection when creating their first internal repository. GitHub configuration is optional and no longer gates the business page.
- Native bare Git storage, validated refs, exact-old-SHA updates, bounded Git processes, disabled external protocol access and repository-supplied hooks, and process-independent repository locks.
- Brokered internal workspace preparation, inspection, publication, refresh and cleanup. Core resolves persisted repository/assignment authority; operations recheck active employee/team membership and repository policy. Guests receive sanitized snapshots and metadata, not Git credentials or host paths.
- Publication writes native Git commits to the assigned work branch with atomic expected-old-SHA updates and durable receipt refs. Retries reuse the same commit and reject altered content. Main/default-branch writes are rejected by publication. Changed files are persisted with the proposed change.
- Preparation initializes an empty repository on first use, resolves an exact commit, preserves tracked files despite release-archive attributes, and materializes LFS assets. Publication converts LFS-tracked assets back into verified pointers without executing repository filters. Gitlinks are retained; submodule content is not materialized.
- Refresh replaces clean snapshots at the latest work-branch revision (or default branch before publication), rejects conflicting local edits, and recognizes a completed import after a lost response. Cleanup retains dirty work when requested and tolerates a lost response after removal.
- Internal proposed changes use the existing exact-SHA QA, signed lead authorization and optional administrator approval workflow. GitHost merges with expected-head verification, conflict rejection and atomic merge receipts. Replayed merges cannot switch source/target identity. Publication status changes and supersession are persisted.
- Business page: assign, inspect, edit and revoke team repository access; choose primary repositories and merge approval policy with revision checks. Inspect proposed-change status, exact-SHA QA and diffs, including the original review diff after merging. Publication links open the repository/work branch directly.
- LFS object storage supports filesystem and S3-compatible endpoints (including MinIO), repository-scoped keys, atomic filesystem publication and SHA-256/size validation. Authenticated Git LFS batch/basic upload and download APIs are exposed; LFS locks are enforced for Git pushes, agent publications, merges and ref changes.
- Settings source-control page displays effective storage locations, repository readiness, and optional GitHub configuration. Repository readiness probes file creation, flush, rename, and the Git executable; it is not an S3 connectivity or backup check.
- Aspire forwards storage configuration to GitHost. Docker Compose includes GitHost, persistent data and a private shared-key volume. The running local app must be restarted to load changes.

## Assignment-scoped QA history

`InspectGitWorkspaceRequest.IncludeHistory` extends the existing `git.workspace.inspect.v2`
read grant. `GitWorkspaceCapabilityHandler` rechecks the caller's workspace, current work attempt
and scoped grant. `AgentWorkspaceBroker.ReadAssignmentHistoryAsync` derives the repository,
assigned source SHA and current non-superseded publication from persisted ticket/revision records.
Current repository/team membership and installation checks apply on every page. No agent receives
a clone credential, arbitrary ref selector, Git shell or publication authority.

`InternalGitRepositoryStore.ReadHistoryAsync` and `ReadGitHubHistoryAsync` return at most 100
ancestor commits per page (offset 0–10000), capped subjects with explicit truncation, parent SHAs,
the publication's first parent, and current default-branch ancestry. GitHub reauthorizes the private
repository and completes the trusted cache's shallow graph before reading; failures leave evidence
unavailable. No history read pushes or changes remote refs. A current graph observation does not
prove the historical moment or intent of feature-branch creation.

QA's `GameQaInputWorkspace.HistoryTool` exposes `read_assigned_git_history` only for code-task
reviews, checks the unchanged source/repository/SHA and journals the returned evidence. Subjects
are untrusted repository text, not instructions. QA must follow pages and assess the actual
criterion; missing/truncated evidence and historical nonconventional subjects are not passes.

New platform initialization/import, candidate, conflict-workspace and merge subjects use
`chore(repo): ...` or `chore(delivery): ...`. Adrian and Daniel generate `feat(task): ...` subjects
with normalized whitespace and bounded length. Existing commits are never rewritten. Existing
merge receipts with the legacy subject remain replayable only with the same authenticated
request identity and parents.

Roll out Core, AgentHost and GitHost together with SDK 5.2.0, then publish/install QA 5.2.0,
Adrian 4.1.4 and Daniel 2.1.3 through the normal release and **Installed Agents** update flow.
Local test/pack output is not installation. Drain in-flight developer publications before updating:
an unknown legacy request must retain its original message/idempotency terms, not be resent under
a new subject. Afterwards, retry the failed stage through the normal work interface and re-review
the exact assigned source. Old nonconventional history still needs an explicit legitimate workflow
resolution; this change neither waives the requirement nor records acceptance.

UI gap: source-control browsing exists, but there is no dedicated ticket panel showing QA's scoped
history pages, publication/assigned-SHA binding and criterion verdict together. These are currently
available through typed inspection and the QA journal. Release preparation/package verification is
also a developer CLI workflow; Installed Agents is the supported deployment UI.

## Exact candidate browsing

`InternalGitRepositoryStore.InspectAsync` also accepts a full 40-character commit ID for an
exact published-candidate review link. The object must be a commit reachable from a retained
branch or tag in the authorized repository; abbreviated IDs, revision expressions, tree/blob
objects and unreferenced commits are rejected. `InternalRepositoryDetail` labels the pinned
revision in its selector and preserves it while browsing files. Moving a branch does not change
the source displayed by an existing exact-candidate link.

## Business default provider

Managers choose the default provider and approved template on the business source-control page. New businesses and businesses without an explicit setting use the empty internal Git template. A connected Managed GitHub organization or personal account with source-access/provisioner installations and an enabled, policy-approved template can be selected instead. GitHub creation currently requires an approved template.

An agent request with an empty template ID resolves the business setting; explicit template IDs keep their provider. New requests retain the resolved connection, template, policy revision and whether the caller used the default. Changing the default affects subsequent requests, not existing repositories or queued/replayed requests. Default and explicit requests cannot reuse the same idempotency key interchangeably. Legacy request rows retain the previous replay rules. An unavailable or disabled selection blocks new creation rather than silently redirecting it to internal Git.

Both internal and GitHub agent provisioning require an active team assignment and capability grant. Workers recheck connection readiness, template approval, team membership and the agent grant before creation. Existing per-connection quotas and approval policies remain authoritative. Manager settings updates use revision checks and audit events.

Apply migration `20260905224730_AddBusinessSourceControlDefaults` before running the updated services. It adds the business settings table and nullable request-origin flag without changing existing repositories. The migration is present in the repository. The running business page successfully reads business defaults after the user’s server restart; this task did not directly apply database migrations.

## Git client access

Open an internal repository on the business source-control page and expand **Git client access**. Create a named token, save it immediately, and use username `csweet` with that token as the password in the client's credential manager. The page provides the clone URL. Tokens expire after 1–90 days, are shown once, and only their SHA-256 hashes are stored. Active human members can create read-only tokens; managers can create push tokens. Members list/revoke their own credentials, and managers can inspect/revoke all credentials for that repository. Every Git and LFS request rechecks the credential's repository scope, expiration, revocation and current human membership; push also rechecks current manager permission and active repository status.

Clone, fetch, pull, branch/tag pushes and Git LFS batch/basic transfers use standard HTTP endpoints on Core at `/git/{business}/{repository}.git`. GitHost remains private behind signed service authentication. A host-owned pre-receive hook protects active agent branches and disallows unsupported ref namespaces. Default-branch writes require an explicit additional option when creating a manager push token; this is intentional direct human administration, separate from the governed agent merge workflow. Non-fast-forward branch updates are rejected. Internal receipt refs are hidden and cannot be overwritten by Git clients. Credential lifecycle and push transfer attempts are audited; a completed transfer audit event does not by itself imply every ref update was accepted.

Human Git/LFS requires HTTPS, with an exception for direct loopback development connections. Set `CSweet:SourceControl:PublicGitBaseUrl` on Core when its externally accessible origin differs from the request origin. TLS reverse proxies must be explicitly trusted via `CSweet:Http:KnownProxies` (an array of proxy IP addresses); forwarded HTTPS headers from arbitrary clients are not trusted. The bundled nginx configuration forwards `/git/` and preserves the public port. A production reverse proxy must terminate TLS and forward the correct protocol through the configured trusted proxy path; the stock plain-HTTP Docker endpoint alone does not enable remote credential transport.

Current buffered client limits are 128 MiB per Git request or LFS object, and 256 MiB per Git response. The backing LFS storage's larger configured object limit does not override this transport limit. Larger streaming transfers, resumable object upload, and range downloads remain future work. Native Git and Git LFS tests run against an isolated localhost HTTP server; the supplied Z: NAS and disposable local MinIO recovery are covered below; production TLS proxy deployment remains unverified.

The transport follows the [Git HTTP protocol](https://git-scm.com/docs/gitprotocol-http) and [Git LFS batch/basic transfer API](https://github.com/git-lfs/git-lfs/tree/main/docs/api).

## Agent repository creation

The Video Game Producer submits the approved project title to `GitWorkspaceCapabilityHandler.ProvisionRepositoryAsync`. Headquarters turns it into a repository name such as `prism-breaker`, applies the business prefix, and appends the project ID if that name is already registered or reserved on the connection. The existing Producer provisioning key also accepts the legacy placeholder and returns the original receipt across an upgrade or a project title change. A manager can rename a previously created internal repository from its Settings tab while retaining its repository ID and clone URL.

The existing `source-control.repository.provision.v2` capability now accepts the built-in internal empty repository when `TemplateId` is omitted/`Guid.Empty`. An explicit approved template ID continues to select its connection, including Managed GitHub. No external SDK package change is required for this existing request shape. The agent must hold both the runtime capability and the scoped organization grant; package identity no longer limits creation to two named agents.

New businesses default to enabled internal creation, a quota of 100 active managed repositories, and no per-repository manager approval. These defaults do not grant the capability to agents. The business page's **Agent repository creation** panel manages enablement, quota, optional manager approval, prefix, initial branch, default team and recent request status. Existing businesses initialize this policy when the manager opens these controls or an authorized agent first requests an internal repository. An explicit opt-out is preserved.

An agent with exactly one active team uses that team when the policy has no default. With multiple teams, a manager selects the default; the requester must belong to it. Creation attaches the repository to that team and makes it primary only if the team has no active primary repository. Pending and approval requests reserve quota. Connection concurrency tokens serialize concurrent agent quota reservations. The worker rechecks current scoped grants, enabled installation, active team membership and policy revision before creating storage.

Internal creation persists an immutable repository ID before contacting GitHost. A storage/transport failure leaves a recoverable provisioning request; after two minutes the worker resumes with the same ID. Revoked authority and changed policy fail the request instead of creating storage. Changing a policy deliberately invalidates queued requests authorized at the previous revision. Existing Managed GitHub provisioning retains its current template and approval behavior.

## Storage configuration

Configure GitHost through `CSweet:SourceControl:Storage` (environment variables use double underscores). Configuration is deployment-owned; editing a path does not relocate data.

```json
{
  "CSweet": {
    "SourceControl": {
      "Storage": {
        "RepositoryRoot": "/mnt/company-nas/csweet/repositories",
        "ExpectedStoreId": "company-source-control",
        "TemporaryRoot": "/var/tmp/csweet-git",
        "Lfs": {
          "Provider": "s3",
          "ServiceUrl": "https://minio.company.internal:9000",
          "BucketName": "csweet-lfs",
          "KeyPrefix": "source-control",
          "Region": "us-east-1",
          "ForcePathStyle": true
        },
        "Backup": {
          "Provider": "filesystem",
          "RootPath": "/mnt/company-nas/csweet/backups",
          "ExpectedStoreId": "company-backups"
        }
      }
    }
  }
}
```

The default repository root is the current service user's local application-data directory under `CSweet/SourceControl/repositories`. Temporary work defaults to the system temporary directory under `csweet-git`. LFS and backup filesystem locations default to sibling directories of the repository root.

A custom repository root must already contain `.csweet-git-store`, whose text equals `ExpectedStoreId`. Provision this marker on the intended mounted storage using the service account. Missing/mismatched markers fail closed without initializing replacement local storage. Windows UNC paths and mounted SMB/NFS paths are accepted. NAS storage must support exclusive file access, atomic rename and durable writes; verify the actual appliance configuration before use. Run only one active GitHost per repository store.

A separately configured filesystem LFS or backup `RootPath` requires its own `.csweet-object-store` marker and the corresponding `Lfs:ExpectedStoreId` or `Backup:ExpectedStoreId`. S3 uses `AccessKeyId`/`SecretAccessKey` from operator-provided configuration or the AWS SDK's credential chain. Do not commit credentials. Use HTTPS except for loopback endpoints. Buckets must be provisioned and private.

In Docker Compose, `CSWEET_GIT_DATA_VOLUME` defaults to the named volume `csweet-git-data`. It can instead be an absolute NAS mount path, mapped to `/data`. The default named volume receives the image's `repositories/.csweet-git-store` marker. For a NAS mount, provision `/data/repositories/.csweet-git-store` on that share and set `CSWEET_GIT_STORE_ID` to its contents. Mount credentials belong to the host, not to C-Sweet repository records.

GitHost creates its private service key once in `/trust/git.key`; consumers receive this volume read-only. Aspire continues to use its existing generated trusted-service key. Neither mechanism involves an external hosting account.

For relocation: stop writers, copy repositories and LFS objects with metadata, verify Git integrity and LFS hashes, configure the new locations and matching identities, restart, verify reads/writes, then retain the original until the operator explicitly retires it. Changing configuration alone does not migrate data.

For a stopped deployment using the standard sibling `repositories`, `lfs`, and `backups` filesystem layout, `scripts/Copy-InternalGitStorage.ps1 -SourceRoot <storage-root> -DestinationRoot <new-root> -WritersStopped` creates a resumable, verified copy without removing the source. It requires a dedicated empty destination or the same copy journal, rejects overlapping roots and links, preserves empty Git directories, verifies every copied file with SHA-256, and runs native Git integrity checks. A retry repairs incomplete/mismatched copies and removes only owned abandoned incoming files. It leaves configuration changes and service restart to the operator; it does not copy the application database, migrate S3 stores, or handle independently located storage roots. `scripts/Test-InternalGitRelocation.ps1` passed locally and on the supplied Z: NAS, including resume/repair, exact Git commit preservation, nested-target rejection, and fixture cleanup.

## LFS file locking

Native clients can use `git lfs lock <path>`, `git lfs locks`, and `git lfs unlock <path>` following the [Git LFS locking API](https://github.com/git-lfs/git-lfs/blob/main/docs/api/locking.md). The API supports filtered/paginated listing and verification with locks partitioned by authenticated user. Paths are case-sensitive Git paths and locks apply across the repository. Ownership uses the business user's identity, so token rotation does not transfer or release locks. Lock mutations and verification require current push permission; read access permits listing. Only the owner can unlock normally. A business manager with push access may explicitly force unlock another user's lock; native clients use `git lfs unlock --force <path>`.

The repository inspection panel also lists locks, allows managers to acquire locks, and confirms forced release. Mutations are audited. Locks are persisted atomically beside the bare repository under the existing repository write lock, with a 10,000-lock / 16 MiB metadata limit. Lock creation rejects unsafe relative paths and duplicate path ownership. Revoked credentials and inactive/downgraded users are rechecked on every request. Archived repositories expose existing locks for inspection but reject mutations.

Enable Git LFS lock verification in client configuration (`git config lfs.locksverify true`) and use `git lfs track --lockable` for files that need coordinated editing. Verified native Git LFS pushes stop when they change another user's locked asset. GitHost also enforces locks in its trusted pre-receive hook, so disabling client verification or bypassing the pre-push hook does not bypass protection. The authenticated lock owner may update their own locked paths; other callers may not. Checks use literal paths and disable rename detection, external diffs, and text conversion. Existing ref updates compare the before/after trees; new refs compare against their merge base with the default branch (or the empty tree when unrelated); deletion compares against the empty tree. This protects resulting ref contents, not transient edits reverted within unpublished commit history.

Agent publications reject changes to paths locked by another owner before updating refs; governed merges require all changed paths to be unlocked. Publications report the locked path without recording a published commit; merges report `file_locked`. Unrelated changes remain allowed. Manager ref creation/update/deletion also checks locks and requires release before changing locked content. Checks hold the same exclusive repository lease as lock mutations; corrupt lock metadata fails closed. Completed publication/merge receipts remain replayable after a lock is acquired. SDK 3.30.0 exposes assignment-scoped lock listing, acquisition, and release through the separate `git-file-locks` capability group. Core derives the employee owner and repository from the persisted assignment and rechecks current team access. Agents can publish changes under their own locks, cannot force another owner’s unlock, and must release locks before governed merge. Reacquiring an owned path returns its existing lock; releasing an absent lock is harmless. Managers can release orphaned locks. This API currently supports internal repositories. Repository backups intentionally omit live locks; new restores start unlocked.

## Backup and restore

Business source-control managers can create, list, restore, and explicitly delete backups in the Repository backups panel. Backups use `Storage:Backup` with filesystem/NAS or private S3/MinIO storage. S3 archives use multipart upload where needed. Configure bucket lifecycle cleanup for abandoned multipart uploads after process termination.

A completed backup has a native Git bundle, every LFS object referenced throughout reachable history, and a manifest with a SHA-256 archive digest. It preserves branches, tags, internal operation receipt refs, and the default branch. It excludes repository configuration, hooks, credentials, reflog-only/unreachable objects, workspaces, business metadata, access policies, and database governance records. Back up the application database separately for whole-system recovery. The manifest is published last; incomplete archives are never listed as completed backups. Catalog discovery is independent of repository database records and can list a separately mounted backup store while live repository storage is unavailable.

Restore validates the archive hash, Git object graph, refs, LFS inventory, object sizes, and hashes before making a separate new private repository available. Existing repositories cannot be overwritten. Stable backup/restore request IDs support retries after lost responses; a pending database record retains the restore repository identity. Assign team access after inspecting the restored repository. Git receipt refs are preserved as history, but previous credentials and database approvals are not recreated.

The management page queues durable background backup jobs and displays queued, running, completed, and failed status. Failed jobs can be retried with the same identity; finished history can be dismissed without deleting backup data. Restarted workers resume pending jobs. Managers can enable per-repository schedules (1–8,760 hours), keep all backups, or explicitly confirm retaining only the latest 1–100 backups. Retention runs only after a successful scheduled replacement and includes older manual backups for that repository. Schedules default to disabled and use revision checks. Restore remains synchronous. Operations remain bounded by Git process, HTTP, manifest (4 MiB), archive (10 GiB by default), catalog (1,000 backups), and job-history (1,000 per business) limits. Large operations may need operator-adjusted timeouts; a timeout may require retrying with the same request identity. Real NAS and MinIO recovery drills remain required before relying on this for production disaster recovery.

## GitHub agent workspaces

Existing approved private GitHub repositories now support agent inspection, publication, refresh, and cleanup through the same persisted assignment, team membership, and repository-grant checks as internal Git. GitHost revalidates the installation's access to the exact external repository ID before each operation. Installation credentials stay in GitHost; agents receive workspace metadata and a verified pull-request URL.

Workspace preparation and refresh, including private build-source snapshots, carry the persisted GitHub repository ID from Core to GitHost. GitHost requires that ID as well as the approved owner/name and active private status before materializing source. A repository deleted and recreated under the same name is rejected. Missing or malformed saved identities stop before source transfer or workspace import; onboarding must establish the current identity. Deploy Core and GitHost together for this required internal request field; older callers that omit it are rejected. Regression tests cover replaced identities, changed coordinates, public/archived repositories, and missing IDs.

Preparation resumes an existing deterministic work branch, otherwise the default branch, and fetches its exact SHA. Archive attributes cannot hide tracked files or substitute their contents. GitHub LFS preparation downloads original assets through native Git LFS, then verifies pointer SHA-256 and size before exposing files. Publication converts tracked assets into pointers and uploads all referenced assets before attempting the expected-head Git push. An asset upload failure leaves the remote branch unchanged and can be retried with the same publication key. Unresolved pointer text in agent snapshots remains rejected. GitHost must have Git LFS installed (the container image includes it). LFS endpoints are pinned to the approved GitHub repository; basic transfers, explicit storage, and empty include/exclude filters prevent repository attributes from redirecting or omitting assets. Workspace limits currently allow 64 MiB per asset and 512 MiB expanded content. Live GitHub LFS verification is deferred at the user’s request.

GitHub publication uses a durable bare cache under the configured host/NAS repository root, with repository identity metadata, local commit receipts, and a persisted push-attempt record. Keep this cache across GitHost restarts. Pushes use an explicit expected-head lease and cannot overwrite a concurrent branch update. A retry after a lost response reuses the exact commit if GitHub still confirms it; uncertain pushes or subsequently deleted/replaced branches require refresh and a new publication key. Publication never targets the default branch. GitHost creates or reuses an open pull request only after checking its exact head SHA, branches, and repository IDs. Existing QA and governed merge checks still apply.

Native Git tests use isolated local bare repositories to verify branch races, lost responses, deleted-branch retries, manifest validation, unresolved-pointer rejection, LFS upload failure/retry, and verified LFS materialization. Tests substitute the provider asset transport; they do not independently validate the native Git LFS network exchange. Mock GitHub API tests verify pull-request creation/reuse and reject closed, foreign-repository, or changed-head responses. Live GitHub transfer remains unverified.

Managed GitHub creation now accepts organization and personal-account installations. Both Apps must belong to the same approved account, creation must use an approved private template, and the returned repository identity must match before branch configuration. Required private visibility and branch protection still apply; unsupported account plans or protection failures leave the repository quarantined. The UI and default-provider selector support these accounts. This uses GitHub’s [template creation endpoint](https://docs.github.com/en/rest/repos/repos#create-a-repository-using-a-template); empty personal repositories without a template need a separate user-token workflow.

## Business activity inspection

The business source-control page resets component state when changing businesses and ignores stale dashboard/setup responses. Backup cards are ordered newest-first and displayed ten per page. The page includes a manager-only activity panel for the current business's source-control audit events. It offers repository and outcome filters, newer/older navigation, and event details with actor, target, event identity, and trace identity. Default-provider and provisioning-policy updates identify their business settings or connection targets separately from repositories. Historical repository events remain available after repository deletion; the all-repository view includes those records.

The API reads only the current business's `SourceControl` audit category, rechecks active manager membership on every page, and limits responses to 100 entries (25 by default). Descending sequence cursors keep older-page navigation stable when new events arrive. Payloads, metadata, provider errors, and credential material are excluded from the response. Started/completed records describe each recorded operation; a completed Git transport event does not independently prove that every pushed ref was accepted. This panel is an activity view, not a ledger-integrity verification report.

## Business connection management

Connection cards show the business's chosen connection name and expose manager-only details, renaming, and source-access checks. Details include repository counts (including archived repositories), active workspace counts, templates, the current default-provider selection, and the last recorded verification. Renaming uses an expected revision, explicitly tracked persistence, and started/completed connection audit events; it changes only the business label.

The on-demand check probes GitHost's configured repository store for internal Git. For GitHub it verifies the exact installation/account identity, suspension state, and access to the selected active private repositories by external repository ID and owner/name. The response does not expose storage paths, credentials, or provider errors. Checks do not change connection status, permissions, repository selection, or the persisted verification timestamp. GitHub provisioning permissions and LFS/backup recovery remain separate checks. A configured installation alone is not presented as a successful live access check.

Connection management also includes a disconnect dependency preview. The default disconnect action requires an unused GitHub connection. Managers can explicitly choose to suspend dependent access while retaining repositories and history; this also disables creation policies and templates. Active workspaces, outstanding publications, active delivery builds, unfinished provisioning/setup, and use as the selected project default block both routes. Connection details explain the impact and require the exact current name. Internal Git remains available. The mutation rechecks the plan, requires the exact current name and revision, uses a serializable transaction on relational databases, revokes C-Sweet credentials, and records started/completed audit events. It retains connection identity and history and does not uninstall a GitHub App or delete remote data. Authenticated onboarding can reconnect the retained record, preserving a custom label and clearing the disconnected timestamp; revoked C-Sweet credentials stay revoked.

## Repeatable MinIO integration test

Run `./scripts/Test-InternalGitMinio.ps1` from PowerShell with Docker available and a cached `minio/minio:latest` image (or pass `-Image` with a cached image ID). The runner never pulls an image, mounts host storage, or uses application storage credentials. It starts a disposable loopback-only container, creates a unique test bucket through the test fixture, and removes the bucket and container after the run. It restores the previous process environment afterward. Ordinary unit-test runs skip this opt-in test when `CSWEET_TEST_MINIO_ENDPOINT` is absent.

The integration passed locally using image ID `sha256:14cea493d9a34af32f524e538b8346cf79f3321eff8e708c1e2960462bd8936e`. It publishes an 18 MiB binary LFS version followed by a second version; verifies a multipart S3 backup by size and ETag, private anonymous access denial, idempotent backup creation, and business-scoped catalog listing; deletes the source Git repository and its original LFS objects; restores both historical assets and exact branch/tag refs into a new repository; verifies restore replay; and rejects a subsequently corrupted archive. Backup deletion and temporary-container cleanup also passed. This proves the local MinIO integration, not NAS filesystem semantics, production credentials/TLS, or disaster recovery of the application database.

## Repeatable filesystem and NAS integration test

Run `./scripts/Test-InternalGitFilesystem.ps1 -StorageParent '<absolute directory or UNC path>'` with a pre-existing local or mounted share directory. The opt-in fixture creates a unique `csweet-storage-test-*` child, verifies ownership before cleanup, and never removes the supplied parent. It exercises durable-write/rename readiness, native Git publication, exclusive repository access, filesystem LFS, backup creation, recovery after removal of source Git/LFS data, exact restored refs/assets, and rejection of a mismatched storage marker.

The test passed on the user's network-backed `Z:\` drive in about 20 seconds, and cleanup left no test directories. A local run under a longer workspace path exposed Git for Windows rejecting an absolute restore staging `GIT_DIR`; Git commands now execute with the repository as their working directory and `--git-dir .`, including backup object enumeration. The long-path local regression passed after that change. The NAS result covers this Windows client and mounted share during normal operation; it does not establish multi-client locking, power-loss durability, or unattended service-account access to a mapped drive. Configure a service-visible UNC/mount path for deployment and verify access under the GitHost service identity.

## Agent Git push rules (2026-11-10)

`InternalGitHttpRequest.AgentBranch`, `AgentBaseCommitSha` and `AgentMaximumBlobBytes` put `InternalGitRepositoryStore.ExchangeAsync` in agent mode. The trusted pre-receive hook then accepts a push only for `refs/heads/<AgentBranch>`, never as a deletion, only when the new tip descends from the assigned base commit, with no symbolic link or submodule entry added or changed between the previous tip (or the base) and the new tip, and with no new blob above the limit anywhere in the pushed history. Protected-branch rules for people are skipped in this mode because the allow-list is stricter; file locks still apply. Non-fast-forward updates stay refused by `receive.denyNonFastForwards`. The values reach the hook as validated environment variables, never as script text. A rejection travels back through the Git protocol, so the pusher sees the reason.

`AgentWorkspaceBroker.GitAsync` authorizes one exchange through `AuthorizeWorkspaceOperationAsync`. `git-upload-pack` requires the `snapshot-pull` operation (preparation authority) and `git-receive-pack` requires `publish` (publication authority), so QA and revoked assignments are refused exactly as they are for snapshots. It supplies the workspace branch, `BaseCommitSha` and `WorkspaceSyncTransferOptions.MaximumGitBlobBytes` (default 10 MiB; larger files must use Git LFS). Internal repositories only.

Headquarters now exposes this through `AgentWorkspaceGitEndpoints` at `/git/workspaces/{workspaceId}/{assignmentRevision}`. Smart HTTP uses `GET info/refs?service=git-upload-pack|git-receive-pack` and `POST git-upload-pack|git-receive-pack`. Both require the runtime's bearer access token and `Mcp-Session-Id`, authenticated by `McpAgentSessionService` through the same ingress policy as MCP. `GitWorkspaceCapabilityHandler.GitAsync` checks the session capability, installation-owned workspace and current assignment using the file-lock context path. Reads require preparation authority; pushes require publication authority. A receive-pack POST runs inside `RuntimeCheckpointGate`, fencing writes from replaced runtimes. AgentHost derives the Core operation from the requested Git service and loads the workspace key from persisted state; callers cannot supply repository, branch, base commit, actor or policy values.

`CoreWorkspaceBrokerClient.GitAsync` forwards to `/agent-broker/v2/workspaces/git`, authenticated by `AgentBrokerAuthenticationMiddleware`. The Core endpoint calls `AgentWorkspaceBroker.GitAsync`, independently rechecking the persisted assignment and repository access. Binary Git bodies, protocol content types and hook rejections survive the exchange. Gzip request bodies are bounded after decompression. This first route buffers bodies and limits ingress and returned bodies to 16 MiB to match the current guest broker ceiling; frame overhead and configured broker limits can reduce the effective limit further. Larger GitHost limits do not increase the tunnel allowance. Streaming remains separate.

`ExecutionBrokerSessionRunner.RunRuntimeAsync` grants the `git.runtime` purpose. `AgentHostBrokerOperationHandler` permits that purpose only for the exact workspace smart-HTTP route shapes above. **The Office guest route is still absent**, so guests still receive snapshots and cannot yet use this entry point. This change does not publish pushed commits or create delivery records. Still to do: the Office `/git/` route, publication of a pushed commit (`InternalGitPublication` currently rejects a work branch that moved), the full read-only clone workflow for QA and reviewers, GitHub-connected repositories, audit events for agent pushes, and streaming in place of the in-memory transfer limits.

Tests: `AgentGitPushRuleTests` drives a native Git client against `ExchangeAsync` in agent mode; `AgentWorkspaceBrokerTests` covers `GitAsync` authorization. Its tests in `AgentWorkspaceBrokerTests.GitEntryPoint.cs` exercise the session-authenticated AgentHost route through the signed Core endpoint, current grants/assignment/membership checks, Core revalidation, runtime fencing, protocol validation and decompression limits, plus native Git clone/push and hook rejection propagation. `AgentHostBrokerOperationHandlerTests` covers the `git.runtime` forwarding allow-list and binary responses.

## Turning on Git delivery (2026-11-10)

Git delivery is off by default. Development runs turn it on in `src/CSweet.AgentHost/appsettings.Development.json` (since 2026-11-12, after Office 0.15.0 was released). Setting `CSweet:SourceControl:WorkspaceSync:AgentGitDelivery` to `true` for AgentHost makes a prepared team workspace on an internal repository carry its work branch name (`GitWorkspaceResult.BranchName`). An agent built on SDK 5.20.0 or later then delivers with git through its existing calls: `MaterializeAsync` clones, `UploadAsync` and `UploadCheckpointAsync` commit, push and record a checkpoint, `InspectAsync` and `PublishAsync` name the commit at the local branch head. No agent code changes. With the setting off, or for an older SDK, GitHub-connected repositories and personal work, delivery stays on snapshots.

For a `quality` stage or an active `TaskDeliveryReview`, `GitWorkspaceCapabilityHandler` returns the exact review snapshot with `BranchName` unset, including when preparation resumes a retained workspace. Task integration can produce a Story commit newer than the developer's published branch tip. QA inspects the snapshot at the assigned commit. After upgrading AgentHost, retry a blocked QA stage in a fresh QA runtime so the SDK downloads that snapshot.

Inspection of a pushed commit: `InspectGitWorkspaceRequest.PushedCommitSha` travels to Core's `inspect` operation, which asks GitHost to verify the commit (`PublishPushedAsync` with `VerifyOnly`) and reports the files changed since the base and a `--stat` summary, as snapshot inspection does. No snapshot is read.

It also needs an Office that relays Git requests and a runtime image that contains git: Office 0.15.0 or later. Against an older Office the clone fails; SDK 5.22.2 and later then fall back to the snapshot for that workspace and write a `csweet.git.fallback` line to standard error, so the assignment still completes. Earlier SDK versions fail the assignment instead.

Not supported in Git delivery yet: refreshing a workspace onto a newer base (`RefreshAsync`). Personal work uses it, which is why personal workspaces never receive a branch name.

## Git checkpoints (2026-11-10)

A runtime that is about to be replaced saves its source as a pushed commit instead of an uploaded archive. The SDK (5.19.0, `PushCheckpointAsync`) commits, pushes the work branch, then calls `git.workspace.sync.v1` with direction `checkpoint` and the pushed commit. `GitWorkspaceCapabilityHandler.SyncWorkspaceCoreAsync` requires publication authority, runs under `RuntimeCheckpointGate` like a snapshot push, and asks GitHost to confirm the commit through Core's `verify-pushed` operation (`PublishPushedAsync` with `VerifyOnly`: the work branch tip must be exactly that commit and descend from the base; nothing is recorded in the repository). Only then does it store the commit as `SourceControlWorkspace.CheckpointDigest`, with the runtime, time, command class, input fingerprint and resume summary, exactly as for a snapshot. `AgentWorkInbox.StageResourceHandoffAsync` is unchanged: it compares the receipt digest with the stored one.

Direction `resume` returns the repository's memory profiles and the stored resume summary without any source transfer; the SDK calls it after `CloneAsync`. It needs preparation authority.

Checkpoint commits stay on the work branch (decision of 2026-11-10) and are merged with it.

Tests: the verify-only cases in `AgentGitPushRuleTests`, `AgentWorkspaceBrokerTests.VerifyingAPushedCommit...`. The AgentHost sync handler changes have no direct test yet.

## Publishing pushed commits (2026-11-10)

An agent that delivered with git publishes by naming the commit it pushed (`PublishGitWorkspaceRequest.PushedCommitSha`, SDK 5.18.0). AgentHost validates the value and passes it through Core (`AgentBrokerWorkspaceOperationRequest.PushedCommitSha`) to GitHost (`POST /internal/v3/workspaces/publish-pushed`, `InternalGitRepositoryStore.PublishPushedAsync`). Core reads no workspace snapshot on this path. It is available for internal repositories only, and only for the `publish` operation; QA still cannot publish.

`PublishPushedAsync` creates no commit. It accepts the request only when:

- the work branch exists and its tip is exactly the named commit;
- the named commit is not the assigned base commit and descends from it;
- the branch is neither the integration target nor a managed integration branch;
- no file lock held by someone else covers a changed path (otherwise the result is `Locked`).

It then records the publication receipt under `refs/csweet/publications/` in one ref transaction that also verifies the branch tip, so a push that lands during publication makes the transaction fail instead of being published. Repeating the request with the same idempotency key and commit returns the same result; the same key with a different commit is refused. The review diff is computed against the merge base of the integration target and the assigned base, as for a snapshot. The prepare result names the work branch (`GitWorkspaceResult.BranchName`) for internal repositories so the SDK can push to it.

Not covered: the author of a pushed commit is not checked or rewritten; the commit message in the publish request is unused on this path; a workspace that pushed with git cannot afterwards publish by snapshot, because snapshot publication requires the branch tip to be the base.

Tests: `AgentGitPushRuleTests.PushedCommitsPublishWithoutANewCommitAndOnlyAtTheNamedTip`, `AgentWorkspaceBrokerTests` (`PublishingAPushedCommit...`, `APushedCommitIsAcceptedOnlyForPublication`).

## Remaining implementation

- Empty personal-account repository creation without an approved template and guided provider migration remain outstanding. Managed personal-account creation from approved templates and GitHub LFS asset transfer are implemented with automated provider-boundary tests; live account verification is deferred at the user’s request.
- Extend provider-neutral discovery and the SDK surface beyond the current existing request shape, and remove remaining fixed branch/workflow assumptions. Repository provisioning now uses grants instead of named-agent allowlists and supports an empty internal repository.
- Broader scoped grants remain outstanding. GitHub connection disconnection with explicit dependent-access suspension, retained history, active-work blockers, and authenticated reconnection is implemented. Connection inspection, renaming, source-access checks, team assignment/revocation, existing merge-policy controls, and business source-control activity browsing are implemented.
- Larger streaming Git/LFS transfers, resumable object uploads, GitHub agent-owned locks, and production TLS proxy verification. Scoped credentials, human Git clone/pull/push and LFS batch/basic transfers are implemented.
- Durable background backup jobs and explicitly approved scheduled retention are implemented and regression-tested. A verified resumable filesystem copy tool is implemented for the standard storage layout; arbitrary-root and object-store relocation remain operator procedures. Backup browsing is paginated within the existing 1,000-backup catalog limit.
- Explicit, resumable migration of Git history/LFS between providers with verified cutover remains outstanding.
- Offline end-to-end deployed agent delivery, production object-store recovery drills, populated browser mutation workflows, and full deployment testing. Local MinIO recovery, the supplied Z: NAS storage workflow, and the management-page browser smoke checks are verified.

The enterprise settings page loads internal storage and optional GitHub setup independently. Failure or malformed responses from either service leave the other diagnostic panel available; authentication or authorization denial hides all administrative data. Tests cover these cases and caller cancellation.

Repository management explicitly tracks records that it changes, including retrying pending creation, repository rename/archive/restore, team primary reassignment/revocation, and provisioning policy/template updates. Regression tests disable default query tracking and clear the context between operations to verify that state and revisions persist, rather than only changing an in-memory entity.

Workspace preparation now shares the operation broker's current team-policy, employee identity, team membership, and active-team checks. Revoking any of those prevents source fetch and snapshot import, for both internal Git and GitHub, even when a previously assigned workspace is still preparing.

An offline service integration test connects persisted broker authority to a real native bare Git store and filesystem LFS. It prepares an empty repository, inspects and publishes code plus a binary asset, verifies publication replay and unchanged default branch, merges the exact SHA through the trusted store, restores code and original LFS bytes, and exercises clean workspace cleanup. The test substitutes the host transport and workspace-volume boundary and seeds the work assignment; it does not prove deployed agent scheduling, HTTP authentication, or the full QA/lead-approval workflow end to end. Those remain separate deployment verification work.

Native Git integration also exercises the governed merge executor with real data-protection signatures. Pending QA and a tampered lead signature prevent host calls and leave the default branch unchanged. A changed work-branch SHA invalidates persisted QA and lead authorization. A lost response after native merge is recovered through the durable Git receipt and existing database job; subsequent replay makes no additional host call. These tests disable default EF tracking and clear the context between attempts. The executor explicitly tracks merge-job and invalidation writes so retries cannot reinsert existing jobs or leave approvals apparently valid in storage.

## Verification

Focused tests cover backup integrity, historical LFS recovery after source deletion, empty repository restore, unavailable backup mounts, restore retry persistence, manager-only backup operations, native Git publication and merge receipts, stale branch rejection, merge conflicts, LFS round-tripping, complete snapshot preparation, dirty refresh/cleanup retries, revoked assignments/team access, repository management authorization, team policy revisions, proposal isolation, exact-SHA governance, native HTTP Git clone/pull/push, protected refs, credential scoping/revocation/expiry, native LFS client round-trips, lock ownership/force-unlock/pagination/revocation and verified-client and bypass-client push rejection, locked publication/merge/ref rejection, on-demand agent provisioning, quota reservations, revoked provisioning grants, recovery identity, and manager policy updates. Application builds use isolated artifacts because the running development app locks its normal output directory. After the user restarted the server, authenticated browser verification confirmed the current enterprise storage diagnostics and business default-provider, internal-repository, activity, connection-management, backup, and provisioning-policy panels. Live GitHost reports host-filesystem repository storage ready; the connection source-access check succeeds. Connection details report the internal default correctly and block internal disconnection. The activity and backup catalogs render their empty states without errors. The provisioning policy shows creation enabled, manager approval disabled, quota 100, and initial branch main. No repositories, credentials, policies, or connection names were changed during this browser check. Populated audit pagination, repository mutations, remote GitHub, and actual backup recovery still rely on automated coverage rather than this live smoke check. The supplied Z: NAS storage test and disposable local MinIO integration passed. Production object-store deployment, appliance outage recovery, and multi-host locking remain unverified.

Set `CSweet:PublicAppUrl` to the user-facing UI origin when Core is hosted at a different origin; internal publication links use it (falling back to the existing SMTP public-app URL and then the request origin).

The Office build guest and its tests now accept a broker-only exact build/commit source reference for offline internal repositories. Core rechecks current repository readiness, business scope, connection state, and the exact commit before materializing build source. The build broker never falls back to public network fetch when a trusted source provider fails. This requires rebuilding and deploying the Office toolchain guest image through its normal certification workflow. Core tests and Office guest tests pass; deployed guest verification remains outstanding. The additive agent file-lock API is packaged as SDK 3.30.0 with synchronized authoring defaults and downstream pins. Office and WorkManagement contract packages are unchanged.

Latest verification: the source-control suite passed 170 tests (two opt-in environment fixtures were not enabled in that run; separate NAS/MinIO results are above). SDK 3.30.0 passed 121 SDK tests plus two sample tests, was packed and its nuspec version verified. A fresh generated agent passed seven template tests. C-Sweet passed 79 focused tests with sibling SDK and contract references disabled. Additional tests cover explicit lock capability denial and preservation of older backups after failed replacement or schedule disablement. The AppHost build passed without warnings or errors. The running browser serves an older UI; the original business URL now denies access, while the currently focused business shows internal Git as its default and an empty repository catalog. Latest backup scheduling UI verification awaits the updated running services.

Backup scheduling isolates busy, unreadable, and malformed schedule records to the affected repository and logs a business-scoped warning. Other repositories continue scheduling; repaired or released schedules resume on the next pass without duplicating already queued jobs. Both held-file-lease and corrupt-JSON recovery regressions pass (six backup-job tests total); the GitHost build has no warnings or errors.

After the next server restart, live verification exposed an API startup failure in the connector dependency endpoint: ASP.NET interpreted the service’s instance `BindAsync` method as a request binder. The endpoint now explicitly injects that service with `FromServices`; a regression test constructs the entire plugin setup endpoint collection without starting network services. That test passes. The running API must be restarted with this correction before live source-control verification can resume.

## Live verification after startup repair (2026-09-06)

The API starts successfully after the user restarted with the explicit service-injection fix. The authenticated source-control page for business `19441058-07aa-4796-a567-2c719ae2bdd2` loads the updated controls and internal default provider. Enterprise storage diagnostics report the host repository store ready and show the expected filesystem LFS/backup paths. GitHub remains unconfigured and was not tested live, per the user’s preference.

Live management verification created `csweet-verification-20260906`, inspected its Ready state, main branch, empty history, and unassigned team access, then queued backup `1495573c-d62a-449c-97a8-2823ef8624fe`. The worker changed the job from Queued to Completed. The backup card displayed its digest, empty-repository contents, and main default branch. Restore created `csweet-verification-restored-20260906` as a separate Ready repository. Both test repositories were subsequently archived successfully. Their backup and audit records remain for inspection; no credentials or team grants were created, and automatic backups were not enabled. The automatic-backup editor correctly loaded disabled/24-hour/keep-all defaults. Audit refresh showed Started and Completed records for creation, backup queueing, restore, and archival updates.

This closes the latest live-page/startup blocker and verifies populated create/inspect/backup/restore/archive/audit flows. Live schedule changes, permanent deletion, credential issuance, and populated Git/LFS content still rely on the corresponding automated tests. Production deployment/certification and the other implementation items listed above remain separate outstanding work.
