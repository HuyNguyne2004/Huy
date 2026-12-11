# Employee shared-store shortcut retirement

Date: 2026-12-06 (Asia/Saigon). Authorization: user explicitly requested removal of the Employee **Share vào kho chung** feature with all its code. This record supersedes requirements to create or materialize DepartmentSharedLinks. It does not retire normal user/team file/folder sharing, View Shared, the actual department shared drive or lifecycle handover.

## Removed implementation

- Employee DriveView grid/list share/unshare actions and link badges; UserPortal state/callbacks and SelectSharedFolderModal.
- The department shared-store manager's unshare-link callback, link-only API methods/endpoint constant, DTO flags IsSharedLink/IsSharedToDepartment and corresponding mappers.
- POST/DELETE /api/files/{id}/department-share, their request/command/handler/DTO and dedicated messages. These routes are absent rather than a hidden UI capability.
- DepartmentSharedLink entity, EF configuration/DbSets and dedicated creation/read/cleanup/materializer services/interfaces/DI registrations.
- The link-specific ACL grant/query path and merging of linked private files into shared-store/department listings.
- Link cleanup from file/folder trash, purge and expiry. Existing trash/purge/quota/security behavior remains.
- Link materialization pre-steps in employee/department-admin offboarding and employee department transfer. These flows continue using DataHandoverEngine, ordinary FileShares/ResourceGrants and physical relocation/recovery.
- Link-only command/read/materialization/cleanup tests and link-specific lifecycle scenarios. General sharing, ACL, folder and handover tests remain. ACL regression scenarios now assert that another employee's private file is inaccessible even in the same department, and TenantAdmin membership grants no implicit private-file access.

EmployeeDepartmentTransferResult now names its ordinary shared-file relocation list SharedFileIds. Transfer counts/bytes come from the existing asset-handover and regular-sharing results, rather than from the retired materializer. Existing transfer validation messages are preserved.

## Data and authorization behavior

A shared-store link was a shortcut to a personally owned file, not a stored copy. Removing it does not justify deleting, copying, moving or unzipping the source payload. Source FileEntry/Folder/ZIP/provider mappings, ownership, content versions and quotas remain. Existing personal files no longer appear in Kho chung merely because of these retired shortcuts. Independent regular sharing grants remain effective.

Generated migration **20261206055102_RemoveEmployeeSharedStoreLinks**:

1. Increment AuthorizationVersion (and UpdatedAt) for existing files referenced by the old link table, without changing content DocumentVersion.
2. Queue one idempotent DocumentPermissionsChanged event per affected file through the existing DocumentOutboxMessages pipeline. This follows the same authorization-version/content-version convention as normal file sharing. Retried DML skips files already represented by the migration's event key.
3. Drop DepartmentSharedLinks only. No FileEntries, Folders, FileShares, ResourceGrants, content versions or provider data are deleted.

The source file's own TenantId is used for the refresh event. Authorization invalidation is retained even for malformed legacy link tenant metadata. Historical migrations remain immutable. Down recreates an empty link table and its indexes/foreign keys, but cannot restore discarded links or reverse authorization versions/outbox effects. Restoration of old links would require an explicit backup-based decision, not silent rollback.

## Deployment boundary

No user database was accessed/migrated and no cloud operation was performed. Apply pending migrations through the normal coordinated process before starting updated replicas; the previous RetireStorageProviderTransfers migration is also still pending in this workspace and has its own old-job settlement guard. Back up link metadata if history is needed. Drain writers/old replicas and run updated authorization/index workers so queued refresh events are processed. Avoid mixed versions: old code queries/recreates the removed table. MySQL DDL is not generally transactional; keep a metadata backup.

## Verification

- API Release build passed with zero errors (existing warnings remain).
- Integration-test project compiled successfully. Docker daemon was unavailable in this session, so real MySQL migration/outbox/locking execution was not performed.
- Frontend TypeScript checking and production build to a temporary output directory passed; the usual large-chunk warning remains. Tracked dist output was preserved.
- Final full backend unit run: **1,132 passed, 7 skipped, 7 failed** out of 1,146. All remaining normal sharing/folder/ACL/offboarding/department-transfer scenarios passed in that run. The seven failures match the previous task: two DisplayTime date-format tests and five unchanged DepartmentAdmin self-setup tests missing the required StorageProviderId.
- An initial focused run had 313 passing tests, 4 skips and one transient OffboardDepartmentAdmin invite-lead failure. That test passed in isolation and in the final full run; no root cause for the transient failure is asserted and no unrelated invitation code was changed.
- Final frontend run: **218 passed, 4 failed** across 39 files. The same four TenantManagementView.invitations / TenantDepartmentDetailView.invitations failures remain.
- EF reported no pending model changes. Generated SQL was inspected: authorization-version update, permission-refresh outbox insert, DepartmentSharedLinks drop and migration-history entry only.
- Source scans found no active retired entity/service/command/DTO/callback references outside historical/generated migrations. Backend/frontend diff whitespace checks passed.

Logs and reviewed SQL are in the local temporary directory with the remove-shared-link- prefix. No dependency/configuration/secrets, Git commit/push or deployment was changed/performed. Earlier workspace work was preserved.

## Configured-environment acceptance

With dedicated test data, confirm the Employee action/modal and shared-store link badges/actions are absent and the retired routes return 404. Verify existing source files remain private/owned, old shortcut-only readers are denied after upgrade, independent user/team grants and folder sharing still work, and actual Kho chung files remain browsable/downloadable. Process the permission-refresh outbox and verify expiry/trash/purge plus employee/department-admin offboarding and department transfer. These live checks have not been claimed as completed locally.
