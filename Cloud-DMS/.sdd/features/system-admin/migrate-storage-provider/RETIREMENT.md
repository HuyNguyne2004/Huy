# Provider-transfer retirement and quota-policy UI removal

Date: 2026-12-06 (Asia/Saigon). Authorized by the user's request to remove SystemAdmin Storage Providers → “Di chuyển dữ liệu” with all its code. The user subsequently confirmed that the second section is “Chính sách yêu cầu Quota của Tenant” in the SystemAdmin tenant-details window; no matching DepartmentAdmin section existed in the current checkout.

## Removed

- StorageMigrationPanel, its open button/state, provider migration badges/counters, client API module and DTO properties.
- StorageMigrationsController and all /api/admin/storage-migrations endpoints.
- StorageMigrationService/Processing, worker registration/implementation, Google transfer endpoint/factory, checkpoint protector and dedicated interfaces.
- Dedicated migration entities, EF configurations/DbSets and provider migration-only fields. Related upload/quota calculations now use ordinary provider capacity without retired transfer reservations.
- Transfer-only unit/transport tests and transfer/cutover integration scenarios. Shared-writer and ordinary-move recovery tests remain under StorageOperations/StorageOperationGateIntegrationTests.
- The confirmed tenant quota-policy UI section, unused QuotaFeatureToggle component/export and its client-only toggle helper/endpoint constant. Existing server-side quota feature configuration, values, request creation, approvals, allocations and metrics remain supported. Removing this section does not silently change existing tenants' settings.

## Shared functionality preserved

Provider transfer is distinct from ordinary physical-first file/folder movement. IStorageTreeOperations, move handlers, StorageMoveOperations, partial-tree provisioning, ZIP handling and targeted failure recovery remain.

The former shared MigrationOperationGate is retained as **StorageOperationGate**, in Infrastructure.StorageOperations. Its middleware is StorageOperationMaintenanceMiddleware. Both shared normal-writer fencing and exclusive ordinary-move/recovery fencing remain, including the unfinished-journal check and lease cancellation heartbeat. It no longer queries provider-transfer jobs or has a transfer-route bypass. Background writers and startup/recovery use the renamed service. There is no periodic cloud-tree scanning or new post-mutation verification.

Provider deletion continues to reject file/version/folder/upload/quota references. Credential update retains ordinary connection/quota validation; transfer-specific credential-identity/checkpoint updates are removed with the transfer engine.

## Migration and deployment

Generated **20261206054033_RetireStorageProviderTransfers**; not applied to a user database. Historical migrations are preserved so existing migration chains remain valid.

The migration first checks that old jobs are non-participating, outside maintenance, and in Draft/Completed/CompletedPartial/Cancelled states, and that all provider transfer reserved/retained counters are zero. A temporary CHECK-constrained table rejects unsafe removal before persistent schema changes. This relies on enforced CHECK constraints (MySQL 8.0.16+; the integration fixture targets MySQL 8.4). Do not disable constraint checking for this migration.

After the check, it renames the existing seeded StorageMigrationGate table to StorageOperationGate, drops the four dedicated transfer tables, and removes the four migration-only provider columns. It does not delete providers, FileEntry/Folder mappings, ZIP data or StorageMoveOperations.

Drain API/worker writers, back up metadata and old transfer history, and settle/cancel unfinished transfers with the previous application version before applying this migration. Resolve retained source/staging data before removal. The removed worker/API cannot finish an old transfer after upgrade. Start all updated replicas together after migration; mixed versions use different fence table names and are unsafe. MySQL DDL is not generally transactional, so backup and coordinated rollout remain necessary even though the early guard avoids altering persistent schema on an unsafe-state rejection.

The Down migration recreates empty transfer tables/zero-default fields and renames the fence back; it cannot restore discarded transfer-job history. There was no live database migration, provider data transfer or remote cleanup in this task.

## Validation record

| Check | Observed result |
| --- | --- |
| API build, Debug and Release | Passed; Release has 0 errors and existing compiler warnings |
| Integration-test project build | Passed, 0 errors; locking/recovery tests retained |
| Frontend TypeScript checking | Passed |
| Frontend production build to task-specific temporary output | Passed; existing large-chunk warning |
| Focused backend move/Google transport/upload/quota/provider tests | 130 passed, 0 failed |
| Full backend unit suite | 1,161 passed, 7 skipped, 7 failed |
| Full frontend suite | 218 passed, 4 failed across 39 files |
| EF pending-model check | No pending model changes |
| Generated upgrade SQL | Reviewed guard, fence rename, four table drops and four provider column drops; no file/folder/object deletion |

Backend failures: two unchanged DisplayTimeTests (slash/dash date formatting), four CreateDepartmentAdminCommandHandlerTests and AccountCreationFolderProvisioningTests.CreateDepartmentAdmin_SelfSetupWithoutDepartment_DoesNotCallStorage. The latter five were rerun and analyzed: unchanged self-setup tests omit StorageProviderId, which the unchanged handler requires before allocation for positive personal quota. This removal did not modify that handler or those tests. They are reported, not hidden or patched outside scope.

Frontend failures remain the four TenantManagementView.invitations / TenantDepartmentDetailView.invitations failures seen in earlier runs. No invitation behavior was changed by this task.

Docker daemon was unavailable, so real MySQL migration/guard/locking execution was not performed. No live Google Drive acceptance was performed. Logs and the reviewed SQL are in the local temporary directory with the `retire-migration-` prefix. No configuration/secrets, dependency manifest, Git commit/push or deployment was changed/performed.

Before deployment, run the retained MySQL integration tests and validate the retirement guard on a backed-up test database, then confirm the retired transfer endpoint is unavailable, the two UI sections are absent, and ordinary upload/folder movement/recovery and quota requests still function.

## Pull-conflict resolution — 2026-12-06

User requested investigation/resolution of UpdateStorageProviderCommand.cs after pulling remote changes. Scoped plan: retain the incoming optional credentials/name-only update contract, preserve connection validation/encryption/capacity refresh for supplied credentials, and exclude references to the retired transfer engine. The controller's existing staged nullable ConfigJson change was preserved. The handler was marked resolved in Git; no merge commit was created.

The resolved handler validates credentials before mutating tracked provider state. Name-only updates preserve credentials, connection status and capacity; credential failures leave provider fields unchanged and dispose the adapter. Added UpdateStorageProviderCommandTests for these paths and missing providers.

Verification: dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~UpdateStorageProviderCommandTests|FullyQualifiedName~ProviderCapacityTests' --logger 'console;verbosity=quiet' — 12 passed. API Release build with --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false — passed, 0 errors, 15 existing warnings in other components. No remaining unmerged paths or source/test conflict markers were found. No live cloud or database operation was performed; no retirement feature was restored.
