# Implementation record

Superseding implementation: [partial-tree consistency and validation](../partial-tree-consistency/IMPLEMENTATION.md). The original run below is historical; current code has no after-mutation cloud verification, requires physical empty-folder homes, and retains journal-driven failure recovery.

Scope authorized by the user's explicit acceptance of the physical-first move plan on 2026-12-05. Shadow plan: add stable-ID Google tree operations and durable journal; route ordinary file/folder move handlers through prechecked, provider-acknowledged relocation; fence writers and compensate unfinished moves; expose safe status/preflight reads; update UI waiting/error behavior and tests; generate and inspect a migration without applying it to user databases.

## Components

- Application: IStorageTreeOperations, IPhysicalFirstMoveService, StorageMoveException, StorageMoveQueries, move command/handler updates and IApplicationDbContext journal set.
- Domain/persistence: StorageMoveOperation, configuration, DbSet and generated migration/designer/model snapshot.
- Infrastructure: GoogleDriveStorageService tree operations, PhysicalFirstMoveService, StorageMoveRecoveryWorker and DI registration.
- API: existing move endpoints' optional request key, StorageMovesController, safe error mapping, exclusive move mode in the existing maintenance middleware/gate and startup recovery-aware initialization.
- Frontend: MoveFolderModal progress/duplicate prevention, extended folder-move timeout, uncertain-outcome messaging and Employee portal error display.

## Verification record

Commands run from Cloud-DMS unless otherwise stated; logs/artifacts are in the local temporary directory, not committed. No new dependency, user-database mutation, cloud operation, commit or deployment was performed.

- Final focused command/saga/Google transport run: 56 passed, 0 failed. This includes 12 physical-first scenarios, the command restriction suites, three new Google transport tests and the updated existing move transport test. Transport tests cover parent PATCH, supportsAllDrives, idempotent same-parent retry and the original post-move verification (removed by the superseding revision). Existing Google move transport fixtures were updated to respond to source/destination inspection and verification instead of assuming exactly two HTTP calls.
- New saga coverage includes physical-before-logical ordering, ZIP identity, legacy placement alignment, unexpected children and read-only reporting, lost provider acknowledgements, actual SaveChanges failure via an interceptor, failed rollback/retry, restart compensation, multi-provider retained versions, destination provisioning isolation, empty folders, active uploads and root placement.
- New MySQL integration test verifies exclusive move/shared writer contention, crash-journal writer fencing, migration blocking and recovery access. The integration project is compiled separately; runtime execution requires Docker/MySQL fixtures and is not claimed as passed locally.
- Frontend focused tests passed 9 tests for folder API shape/root moves and waiting for physical confirmation. Frontend typecheck passed on the current checkout. Production build passed with the existing large-bundle warning.
- Full frontend run: 209 passed, 4 failed across 37 files. Failures are in the unchanged TenantDepartmentDetailView.invitations and TenantManagementView.invitations suites; rerunning just those files reproduced 4 failures (3 passed). They do not import the changed move UI/API components.
- Full backend run after transport fixture updates: 1133 passed, 7 skipped, 2 failures in unchanged DisplayTimeTests (expected slash dates, actual dash dates). Date-format implementation/tests were not modified.

Final checks: API Release build passed with zero warnings/errors on the incremental build. Integration test project build passed; its runtime tests were not run because the Docker daemon was unavailable. EF `migrations has-pending-model-changes` reported no model changes; the generated migration SQL creates only StorageMoveOperations, its state index and tenant/actor/request-key unique index (plus the EF history entry). It was generated using a dummy design-time connection, without opening or modifying a user database. Frontend typecheck and production build passed after the final frontend changes. git diff --check is included in the final repository review.

After the final safeguards, the 12 saga tests passed again and the idempotency/superseded-result test passed separately. Both repository diff checks passed. Deployment remains pending the migration and the configured-environment acceptance checklist below.

## Acceptance checklist for the configured test environment

1. Back up metadata and use dedicated test cloud data. Drain all API/worker writers and active uploads before applying the migration/startup.
2. Under a test tenant/department, move ZIP files/packages among nested personal folders and back to the personal root. Verify the Google file ID stays the same, parent changes first and logical placement updates only on success.
3. Repeat for DepartmentAdmin-managed Kho chung and mapped ordinary folders containing multiple nested files. Confirm cross-user/cross-drive/organizational-root moves remain rejected.
4. Introduce a known old metadata-only placement difference and check the read-only report. Execute the folder move and verify file alignment before the root relocation. Add an unregistered physical child and confirm preflight blocks rather than carrying it.
5. Verify missing destination mappings are created under the correct existing tenant/department/personal/shared container. Check retained content versions and multiple Google providers.
6. Share a source folder directly, move it, verify direct grants survive and inherited grants change as expected. Revoke and confirm denial. No copies appear in recipient personal roots.
7. Simulate provider failure and stop a process after a recorded remote step. Restart updated instances and verify compensation, old logical placement and subsequent writer unblocking. Confirm RecoveryRequired stays fenced when remote rollback cannot complete.
8. Check operation status under the initiating actor and verify another actor/tenant cannot read its journal summary. Check that responses/logs do not disclose provider credentials or URLs.

Live acceptance is still required before deployment; local unit/transport tests do not prove Google permissions/shared-drive capability or MySQL locking behavior in the deployment.
