# Implementation and validation record

## Implemented behavior

The accepted [contract](SPEC.md) is implemented locally. There is no cloud-tree scanning worker and no read-after-mutation verification in the relocation/provisioning paths. Recovery reads precede the recorded recovery action.

- `ExternalFolderService`: recursively checks cached Google mappings and parents before use, enforces ancestry bounds/cycle checks, provisions absent branches, supports TenantAdminRoot beneath the tenant, and resolves Google root aliases. Upload destination resolution already uses this service.
- `FolderStorageLifecycle`: chooses one eligible home, persists pending metadata plus `ProvisionFolder` journal, creates/checks the path in an isolated context, and publishes the folder after provider acknowledgement. It also supports transaction-local staging for handover-generated containers/path folders.
- `PhysicalFirstMoveService`: trusts successful provider relocation responses and only materializes each provider's required subtree branches. It rejects an ordinary folder with no physical home; move/rename/restore handlers ensure that home first. Existing durable rollback, authorization revalidation and writer fencing remain.
- `DriveTrashService` / `FileMutationService` / `FileStorageRelocation`: folder restore and independently binned rescue use physical-first operations. File root restore/rescue records current and retained-version relocation before changing logical placement, with completion attached to the caller's commit. Failed outer commits leave compensatable work.
- `StoragePathPreconditions`: checks current file placement before file rename/lifecycle changes where the source path remains valid. A restore whose old folder is missing/deleted uses the dedicated root-relocation path.
- `StoragePlacementRecovery`: records/quarantines handover failures and retries the affected resource only. Production loose/shared handover file relocations persist their forward-recovery record first and include retained versions. Its storage work uses a fresh scope so a caller's already-committed lifecycle transaction cannot invalidate recovery persistence.
- `StorageMoveRecoveryWorker`: dispatches unfinished journals by Kind. It continues polling recorded operations only; no scan of healthy SQL resources or Google storage is introduced.
- Pending flags filter normal folders/files and ACL evaluation; receiver shared-file listing excludes files beneath pending ancestors. Explicit bootstrap/report endpoints provide authorized legacy onboarding without scheduled scanning.
- Provider deletion refuses remaining folder/object references. API maintenance fencing covers create/ensure, move, folder rename and restore/rescue mutations in addition to existing shared writer protection.

No frontend source changes were needed for this revision. Existing move UI changes from the preceding physical-first task remain in the checkout. No new preview/edit/share permission is introduced.

## Schema

Generated migration: `20261205070741_PartialTreePreOperationConsistency`, after `20261205045629_PhysicalFirstStorageMoves`. It adds exactly three columns: StorageMoveOperations.Kind (varchar(32), default Move), Folders.IsStoragePending and FileEntries.IsStoragePending (false defaults), plus the EF history entry. Defaults do not repair legacy cloud placement. Migration/designer/snapshot were generated; no migration was applied to a user database.

## Observed validation

Executed 2026-12-05 from the workspace (project-prefixed paths) or backend root as appropriate:

| Check | Result |
| --- | --- |
| `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --logger 'console;verbosity=quiet'` | 1,142 passed, 7 skipped, 2 failed out of 1,151 |
| New provisioning/partial-tree/recovery tests within that run | Passed: one home for an empty folder, parent-provider preference, no after-create inspection, lost-response idempotent recovery, staged handover commit/restart, failure quarantine/targeted alignment, cached wrong-parent rejection, root-restore compensation and preservation of different provider branches |
| Existing Google transport tests | Passed with pre-inspection followed by PATCH, successful PATCH trusted without a subsequent GET, and idempotent same-parent retry |
| `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --no-restore -c Release` | Passed, 0 errors; compiler warnings remain |
| `dotnet build tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --no-restore` | Passed, 0 errors |
| `dotnet ef migrations has-pending-model-changes --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API --context AppDbContext --no-build` | No pending model changes |
| EF migration script for PhysicalFirstStorageMoves → PartialTreePreOperationConsistency | Generated and inspected; three ADD COLUMN statements only, plus history/transaction statements |
| `git diff --check` | Passed; Git line-ending notices only |

The two unit-test failures are unchanged `DisplayTimeTests.FormatDateTime_FormatsWithVietnamTimeAndSuffix` and `DisplayTimeTests.FormatDate_ConvertsUtcToVietnamTime_CrossesMidnightCorrectly`: expected slash-separated dates, actual dash-separated dates. They already failed in the preceding physical-first test run; date formatting was not changed.

EF reports required-navigation/global-filter warnings for FileEntry relationships with DepartmentSharedLink, FileMetadata and FileShare. Pending content is intentionally unavailable through the principal query filter; recovery/maintenance paths use explicit IgnoreQueryFilters with their authorization/tenant constraints. This warning is recorded rather than described as a warning-free build/model check.

Design-time EF checks used a dummy environment-only connection and did not connect to a user database. Test/build/script logs are in the local temporary directory (`partial-tree-final-tests.log`, `partial-tree-api-build.log`, `partial-tree-integration-build.log`, `partial-tree-model-check.log`, `partial-tree-migration.sql`).

## Deployment acceptance still required

Docker daemon was unavailable, so real MySQL lock/transaction/recovery integration tests were not run. No live Google Drive mutations were performed. Validate Google permissions/shared-drive restrictions, both migrations on a backed-up test database, crash recovery, provider outages and explicit legacy bootstrap in the configured environment. Local mock/InMemory/transport tests do not prove those deployment properties.

The implementation is complete locally; deployment and live repair are outside this authorization. Historical inconsistencies are not declared repaired. An unavailable remote object cannot be reconstructed from metadata, and an unresolved recorded recovery can keep the global writer fence blocked.

## Department-root sibling clarification — 2026-12-10

The user requested tracing earlier changes and ensuring DepartmentAdmin personal, shared and Employee personal folders are siblings directly under each department. Investigation found the current runtime layout and the original shared-context diagram already match that intent. No runtime parent algorithm was changed.

Trace/action record:

- ExternalFolderService.UserRoot resolves both admin and employee roots below the user's Department node. DepartmentSharedRoot resolves below the same Department node. AccountFolderProvisioningService routes both roles through UserRoot and provisions Kho chung separately for the DepartmentAdmin's department. TenantAdminRoot remains a direct child of Tenant.
- Git blame traces both UserRoot and DepartmentSharedRoot department-parent resolution to ca52ce1a, before the changes being revisited. The e3783f64 physical-first/partial-tree implementation added TenantAdminRoot and pre-operation checks, while retaining those parent rules. Ordinary move/lifecycle/worker destinations use StorageNode and this shared resolver.
- ChunkDistributionWorker uses the file's logical folder or its drive root. HandoverPhysicalRelocator targets a DepartmentShared handover container or shared root. Offboarding does not place employee content beneath the manager's personal root. Management permissions and folder grants do not alter physical ancestry.
- Clarified shared context and both move/consistency specs; retained partial trees, checks before operations only, no post-mutation verification or periodic scanning, and recorded failure recovery.
- Added a two-case ExternalFolderService regression test creating the DepartmentAdmin root, two employee roots, shared root and tenant-admin root in different orders. Strict storage mocks require every department root to be created directly under the same department, never under the admin or shared root, and retain distinct ExternalFolder mappings.

Verification: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~ExternalFolderServiceTests|FullyQualifiedName~AccountFolderProvisioningMultiProviderTests|FullyQualifiedName~HandoverPhysicalRelocatorTests' --verbosity quiet` passed **23 tests, 0 failed**, including both new sibling-root cases. The test project rebuilt successfully with existing warnings. Targeted git diff --check passed. No database, live storage, frontend, production code, migration, credential or deployment changes are part of this clarification. Existing remote folder layouts have not been inspected or declared repaired.
