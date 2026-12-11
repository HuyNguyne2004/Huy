> Revision 2026-12-06: the Employee shared-store shortcut (DepartmentSharedLinks) and its materialization/cleanup pre-step are retired. Normal user/team/folder sharing and standard handover remain. Read [retirement record](../../user/share-to-department-shared/RETIREMENT.md).

# Employee offboarding → folder sharing integration

> Current offboarding retry/notification behavior is documented in [RETRY-AND-DELIVERY.md](RETRY-AND-DELIVERY.md). Matching actor-scoped keys replay the saved result after required security submissions, and notifications/emails are staged durably with the handover. Historical retry/email assertions below describe the earlier implementation; sharing and handover isolation boundaries remain.

## Individual-file sharing in handover folders — 2026-12-10

Receiver verification follow-up: four additional HandoverFileSharingTests cases cover handover-root/nested files and same/other-department Employee recipients within the tenant. They run the real FileAclQuery, FileAccessService, AccessPolicyEvaluator, DownloadFileQueryHandler and ZipRangeExtractor against an in-memory ZIP exposed by a simulated range-storage provider. The actual GetSharedFiles direct listing returns the selected file, extraction yields the original bytes/name, sibling files have no read access and the parent receives no folder grant. Viewer update/delete/reshare checks deny access even when those action permissions are present in the simulated account snapshot. Revoking the direct share removes the listing, invalidates the old proof and blocks new downloads before further storage reads. **23 HandoverFileSharingTests passed**, including the existing 19 cases, with `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~HandoverFileSharingTests' --logger 'console;verbosity=normal'`. Frontend inspection confirms SharedFilesView uses the direct shared listing and existing download flow (download-link then USE_PACKAGE_DOWNLOAD fallback for bounded ZIP-backed files). No production source change was needed for receiver visibility/download. This verifies local handler/ACL/extraction behavior, not a deployed browser session, real Redis, MySQL or Google Drive transfer; large-file ticket streaming remains covered separately by its existing download tests.

User explicitly approved fixing individual-file sharing, including nested subfolders, while retaining permission boundaries and adding regression tests/SDD updates. The previous folder correction below did not cover file endpoints: GetFileShares, GetShareCandidates, ShareFile and RevokeShare still compared the actor against the departed employee's preserved OwnerId, returning the owner-only failure (mapped to HTTP 403).

Implementation/action record:

1. Added FileSharingPolicy.CanManageFileAsync and reused it in all four file handlers. Active files must belong to the resolved tenant. Personal files retain their existing owner-only sharing rule. DepartmentShared files require an active same-tenant actor with a live DepartmentAdmin role, membership in the active owning department, matching DriveOwnerId and consistent populated DepartmentId. Historical authorship alone does not authorize management of shared-drive files.
2. Existing TenantAdmin exclusions (including mixed roles), recipient eligibility, self-sharing rejection, role/expiry validation and HandoverLockGuard remain. Viewer recipients cannot manage sharing. SystemAdmin status alone does not authorize shared-file management. Read/share/revoke routes and failure response contracts remain unchanged.
3. Share/update/revoke continue to maintain both FileShares and file ResourceGrants, increment file AuthorizationVersion and emit DocumentPermissionsChanged through the existing outbox. Individual sharing grants only the selected file; it does not grant the handover root, siblings or ancestors. Revoking a direct grant does not revoke any independent folder grant.
4. Preserve historical file OwnerId, folder hierarchy, storage IDs, IsPendingHandover and handover isolation. No storage operation, confirmation/unlock, new frontend control, schema change, migration or historical-data rewrite is needed.

Changed production components: Common/Authorization/FileSharingPolicy.cs, Commands/ShareFile/ShareFileCommand.cs, Commands/RevokeShare/RevokeShareCommand.cs, Queries/GetFileShares/GetFileSharesQuery.cs and Queries/GetShareCandidates/GetShareCandidatesQuery.cs (paths relative to the Application project). FilesController's recipient-list summary now describes department-drive management as well as personal ownership.

Regression coverage: HandoverFileSharingTests adds **19 cases**. Both positive root/nested cases failed before the fix. They now exercise actual command/query handlers and the real HandoverLockGuard, verify legacy/modern grant persistence, updates, recipient View Shared visibility with read-only permissions, revocation, version/outbox effects and preserved author/isolation. Nested coverage uses two directory levels below the isolated root. Denial cases cover foreign tenants/departments, inactive actor/department, revoked roles, Viewer recipients, former authors without management authority, TenantAdmin mixed roles, SystemAdmin alone, inconsistent department metadata, other employees' private files, deleted/binned files and ineligible recipients.

Final verification: **99 passed, 0 failed** with:

```powershell
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~HandoverFileSharingTests|FullyQualifiedName~DepartmentSharedFolderSharingTests|FullyQualifiedName~FolderSharingTests|FullyQualifiedName~SharedFilesTests|FullyQualifiedName~ShareCandidateTests|FullyQualifiedName~OffboardEmployeeFolderSharingTests|FullyQualifiedName~HandoverLockGuardTests|FullyQualifiedName~FileMutationTests|FullyQualifiedName~AccessPolicyEvaluatorDriveTests' --logger 'console;verbosity=normal'
```

Tests use EF InMemory and a simulated authenticated context; file-handler tests do not verify live Redis/session enforcement, MySQL transactions/concurrency, deployed HTTP status mapping or cloud download I/O. File commands retain their existing persistence path; this change does not add the folder mutation coordinator to them. Deploy the backend and retest the existing file-sharing dialog. No commit, push or deployment was performed.

## DepartmentAdmin handover sharing backend correction — 2026-12-10

The earlier UI correction below was incomplete: its existing backend tests did not exercise the folder-sharing entry guard. `FolderSharing.RequireOwnerAsync` accepted only Personal drive owners, rejecting DepartmentShared handover folders before the existing mutation ACL evaluator could authorize their manager. GET `/api/folders/{id}/shares` translated this exception into 403; candidate lookup and share/revoke commands reused the same failing guard.

The entry guard now also accepts an active DepartmentAdmin managing that same tenant's active department drive. The folder's DriveOwnerId must equal the actor's DepartmentId, and any populated folder DepartmentId must agree. Live user/role/department checks reject inactive actors, revoked manager roles, other departments and tenants. TenantAdmin accounts remain excluded, including mixed-role accounts. Viewer grants do not confer share-management authority.

This applies to ordinary DepartmentShared folders, isolated handover containers and nested folders. Personal-folder ownership checks remain. Actual mutation authorization, session checks, HandoverLockGuard, recipient eligibility, transaction rechecks and grant persistence still execute normally. Preserve historical OwnerId and IsPendingHandover; no ownership transfer, unlock, department-wide visibility, migration or historical grant rewrite is required. This correction covers folder-sharing endpoints, not a general rewrite of individual-file sharing guards.

Implementation: `Features/Files/Commands/ManageAccess/FolderSharing.cs`. Regression tests: `DepartmentSharedFolderSharingTests`; its positive cases dispatch through FileMutationService with the real HandoverLockGuard and ACL evaluator, rather than returning mocked mutation success. The shared mutation test fixture accepts an optional real handover guard and carries the actor's actual department into its security snapshot.

Before the fix, all three positive cases failed (ordinary folder, handover root, nested folder). Validation uses EF InMemory and simulated security snapshots/coordinator; deployed HTTP, real MySQL/Redis and cloud behavior are not verified by these tests. The earlier statement that no backend change was required is superseded by this correction.

Final focused verification: **46 passed, 0 failed**, covering DepartmentSharedFolderSharingTests (10 cases), FolderSharingTests, OffboardEmployeeFolderSharingTests, HandoverLockGuardTests, FileMutationTests and AccessPolicyEvaluatorDriveTests. The new cases verify list/candidate reads, grant persistence and revocation through real mutation/ACL/lock services, and reject foreign tenants/departments, inactive actors/departments, revoked roles, Viewer recipients and mixed-role TenantAdmin actors. No frontend source change or migration is needed for this backend correction; deploy the backend before retesting the existing sharing UI.

## DepartmentAdmin Kho chung sharing UI correction — 2026-12-10

User reported that an offboarded employee's handover folder had no Share action, then explicitly instructed "Execute the plan" after reviewing the investigation. Scope: frontend sharing entry points for the managing DepartmentAdmin and regression coverage; no backend permission expansion.

Root cause: SharedStoreView supplied no onShareFolder callback and a no-op onShareItem callback. DriveView additionally excluded every DepartmentShared folder and pending-handover folder from its sharing action. This contradicted the existing EARS-25 department-management bypass. Employee handovers are located in isolated DepartmentShared containers; custody does not make them the manager's personal folders.

Shadow plan and action record:

1. Reuse ShareModal with a typed file/folder target in DepartmentAdmin SharedStoreView. Folder actions call existing folder grant APIs; files and ZIP-backed packages call existing file grant APIs. Success reports the existing notification and refreshes the current listing; access-list loading/revocation and errors remain inside the shared modal.
2. Connect sharing only for the signed-in DepartmentAdmin whose department matches the displayed Kho chung, and only while the backend listing is not read-only. The DepartmentAdmin screen renders a read-only DriveView for actors outside that management context. This screen is mounted only by DepartmentAdminPortal; separate TenantAdmin interim-management screens are unchanged.
3. Let DriveView show a folder-share action when its managing caller supplies the callback and the view is writable, including DepartmentShared handover folders. Personal pending-handover restrictions remain. Do not pass file-share callbacks to the grid/list document context menus in read-only views.
4. Keep IsPendingHandover, recipient Viewer grants and isolation intact. Do not add a confirmation action for DepartmentShared, move the folder out of custody, clear flags or expose it to the whole department. The existing backend HandoverLockGuard and FileShare authorization remain authoritative for every mutation. TenantAdmin exclusions remain; Employee recipients cannot reshare.

Verification:

- 30 frontend tests passed: SharedStoreView.sharing (11), FolderSharingMenus (6), ShareModal (13). New integration tests mount the actual SharedStoreView/DriveView/ShareModal with mocked APIs. They exercise ordinary/handover folder grants, nested folder grants, file grants in grid/list, retained flags/no confirmation calls, same-department role gating and read-only file/folder action hiding. Existing dialog tests cover recipient lookup, grant/revoke calls and errors.
- 21 existing backend tests passed: OffboardEmployeeFolderSharingTests, HandoverLockGuardTests and AccessPolicyEvaluatorDriveTests, including recipient write/reshare denial and department-drive authority checks.
- npm.cmd run lint passed; production build to temporary output passed with the existing large-chunk advisory; targeted git diff --check passed.

No backend source, migration/schema, live offboarding, account, grant, database or cloud mutation occurred. No commit, push or deployment. Component tests and backend unit tests do not substitute for a deployed end-to-end offboard/share test.

Date: 2026-11-01. Scope: future handovers only; no historical share migration.

## Approval and source requirements

The user approved connecting offboarding to the existing folder-sharing flow, then directed
implementation to be reassessed against `.sdd/features/user-lifecycle`.
The applicable business specification is [SPEC.md](SPEC.md), particularly:

| Requirement | Integration behavior |
| --- | --- |
| EARS-05/06 | Preserve the isolated department-shared container, original tree and original author ownership. |
| EARS-07/08 | Keep existing outgoing shares and the core engine's incoming-share cleanup. |
| EARS-12 | Give the designated colleague Viewer access to the handover folder; preserve Employee role and personal quota. |
| EARS-13 | Department-head custody uses existing department drive-management access; no recipient grant is necessary. |
| EARS-14 | Provision the invited Employee and 48-hour activation token; attach the folder grant to that account. Access remains denied until activation. |
| EARS-24 | Recipients can browse and download, but cannot upload, create folders, update/delete files or reshare. Copy-to-personal remains the documented work-continuity workflow; this change does not implement a new copy feature. |

The core engine specification remains responsible for revocation, metadata transfer and outbox events.
Department-administrator offboarding and vacant-lead assignment retain their documented department-shared
management/succession behavior. No additional tenant-administrator sharing rights are introduced.

The older implementation choice in PLAN/TASKS—per-file `FileShare` inserts—is superseded for new
colleague/invitation handovers by one folder-level `ResourceGrant`. The business policy remains
**Read-Only Snapshot**: recipients cannot write. Inherited read access also covers descendants later
added by an authorized manager, as approved in the current chat; the recipient cannot add them.
No existing document review status or human reviewer identity is changed by this report.

## Action record and implementation

1. Read the employee, core-engine, department-administrator and vacant-lead lifecycle specifications,
   relevant plans, and universal-offboarding context; reassess the approved integration against them.
2. Replace new per-file share creation in `OffboardEmployeeCommandHandler` with one user-principal
   Viewer `ResourceGrant` on the newly created handover folder. Increment its authorization version.
3. Keep grant creation, invitation, metadata transfer and audit under the existing database transaction.
   The core transfer engine already emits `DocumentPermissionsChanged` for transferred files; do not
   emit duplicate events or call the HTTP sharing endpoint/nest its mutation transaction.
4. Reject TenantAdmin/SystemAdmin recipients, including mixed-role accounts, and require an eligible
   Employee/DepartmentAdmin recipient. Existing tenant, department and active-account checks remain.
5. Align employee custody's frontend request with EARS-22 by sending the authenticated department
   administrator's user ID. Align result types with the documented backend DTO and clarify read-only
   folder sharing in the modal text.
6. Add a shared-folder browser to View Shared using the existing `/api/drive/shared/children` endpoint.
   It supports shared roots, breadcrumb navigation, nested/empty folders, pagination, download and
   archive-opening callbacks, error states and stale-request suppression. The flat shared-file list
   remains available separately; its filters do not filter the folder browser.
7. Verify the integration through regression tests; record unrelated checkout failures separately.

Backend implementation: `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs`.
Existing `DataHandoverEngine`, `FileAclQuery`, `FileAccessService`, shared-folder queries and sharing
mutation APIs are reused; they were not replaced with an offboarding-specific authorization bypass.
No database schema change, dependency addition, migration or live data mutation.

Frontend implementation is in the separate `Cloud-DMS-FE` repository:

- `src/features/department-admin/components/OffboardEmployeeModal.tsx`
- `src/features/department-admin/DepartmentAdminPortal.tsx`
- `src/features/department-admin/types/departmentAdmin.dto.ts`
- `src/features/user/api/driveApi.ts`
- `src/features/user/components/SharedFolderBrowser.tsx`
- `src/features/user/views/SharedFilesView.tsx`

## Verification

Backend focused command:

```powershell
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter "FullyQualifiedName~OffboardEmployee|FullyQualifiedName~SharedFolder|FullyQualifiedName~SharedFilesTests|FullyQualifiedName~ArchiveAccessTests" -v minimal
```

Focused result: **48 passed, 0 failed**. Coverage includes actual handover grants, nested and empty
folder browsing, future descendants, regular/archive/member downloads through inherited ACLs,
denial of recipient writes/resharing, inactive invitation gating, revocation invalidating an existing
read proof, preservation of independent legacy shares, and repeated requests not creating new handovers.

Full command:

```powershell
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false -v minimal --logger "trx;LogFileName=offboarding-folder-sharing.trx"
```

Full result: **625 total, 622 passed, 3 failed, 0 skipped**. Remaining failures:

- `SharedDriveUploadPermissionTests.Employee_UploadToDepartmentSharedRoot_IsDenied` and
  `OtherDepartmentAdmin_UploadToAnotherDepartmentsShared_IsDenied`: rejection occurs, but the tests
  expect an older generic message instead of the current drive-access diagnostic.
- `AssignVacantDepartmentLeadCommandHandlerTests.Handle_InviteNewDepartmentLead_Email_Success_CreatesUserAndTransfersDataAndSendsEmail`:
  expects no personal quota row, whereas current code creates the zero-quota row described by
  assign-vacant-department-lead SPEC EARS-03c. This integration does not modify that flow.

Two pre-existing CreateEmployee test constructor calls had quota/logger arguments swapped, preventing
test compilation; only those argument orders were corrected. The employee security test now asserts
the current DepartmentAdmin-required denial rather than the obsolete generic message.

Frontend focused command:

```powershell
node tests/offboarding-contracts.mjs
```

Result: **PASS** for actual modal handler custody/colleague/invitation payloads, missing/self-recipient
rejection, actual shared-folder API mapping/pagination, and propagation of revoked-access errors.
These are mocked HTTP contract probes, not browser end-to-end tests.

`npm.cmd run lint` remains blocked by malformed JSX in the untouched
`src/features/tenants/views/TenantStorageView.tsx`. An in-memory TypeScript check isolating that file
reports one further existing error at `src/features/user/views/DriveView.tsx:265` (optional upload
callback invoked without checking it). No diagnostics originate in this integration's changed files.
Those unrelated frontend sources were not edited or silently treated as passing.

Database tests use EF InMemory and mocked provider I/O. Real MySQL transaction rollback, transient
retry/concurrency behavior, SMTP activation delivery, cloud storage and browser interaction remain
integration-verification limits. Repeated-request coverage is not a claim of transient-retry testing.

## Sync-back

Future AI agents should use SPEC for business policy and this report for the current folder-ACL
integration; historical PLAN/TASKS test counts and per-file share details describe the earlier implementation.
Existing historical handovers/file shares are intentionally untouched. No commit, push or deployment
is part of this work.
