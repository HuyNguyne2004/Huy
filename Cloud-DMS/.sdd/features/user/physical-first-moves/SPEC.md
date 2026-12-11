> Revision 2026-12-06: provider-to-provider transfers are retired. The shared writer fence is now StorageOperationGate (StorageOperations), with StorageOperationMaintenanceMiddleware. Apply RetireStorageProviderTransfers before running this version; it renames the fence table and removes dedicated transfer data/models. See [retirement record](../../system-admin/migrate-storage-provider/RETIREMENT.md). Ordinary moves and recorded recovery retain their previous behavior.

# Physical-first file and folder moves

Revision: [partial-tree consistency](../partial-tree-consistency/SPEC.md) supersedes earlier empty-folder and post-mutation-verification behavior. Checks run before operations only; successful provider acknowledgements are trusted. No periodic cloud-tree scan is implemented.

Date: 2026-12-05 (Asia/Saigon). Scope: ordinary move endpoints for Employee/DepartmentAdmin personal drives and DepartmentAdmin-managed Kho chung. User explicitly accepted the updated implementation plan in this chat. No approval for production deployment, live data repair, or cloud acceptance is inferred.

## Business contract

Read [the confirmed folder hierarchy](../../../shared_context.md#storage-folder-hierarchy-and-sharing-contract). Configured storage root contains tenants; each tenant contains departments and its TenantAdmin folder; each department contains employee roots, a DepartmentAdmin root and Kho chung. These organizational containers are not ordinary movable Folder resources. A null destination means the current personal drive root or department shared root, never the provider/tenant/department root.

Clarification 2026-12-10: DepartmentAdmin personal root, Kho chung and all Employee personal roots are **siblings directly under the department folder**. No personal root contains the other accounts' roots. This was already the implemented parent relationship; it does not require changing ordinary move scope or physically relocating existing roots without evidence of a discrepancy.

1. A move SHALL validate current management authority, tenant, source/destination drive, handover restrictions, cycles and naming conflicts before relocating content. Ordinary moves SHALL NOT cross owners, logical drives, tenants or storage accounts.
2. The server SHALL precheck and physically relocate the existing Google Drive objects, trusting successful provider acknowledgements before committing FileEntry.FolderId or Folder.ParentFolderId. Content IDs, ZIP bytes, archive members, ownership and quota usage remain unchanged. Retained live content-version objects move with their file, including versions on another Google provider.
3. A ZIP-backed uploaded folder/batch SHALL remain a file resource. An ordinary folder SHALL move its physical copies on every participating Google provider. An empty ordinary folder must first receive a physical home through durable provisioning; a DB-only move is rejected. Each provider materializes only its required branches and existing folder homes.
4. Direct grants SHALL remain attached to resource IDs; inherited access follows the new parent. Descendant file authorization versions/outbox events SHALL be updated. Sharing creates no recipient-owned copy or physical relocation.
5. Missing destination paths SHALL be provisioned through existing ExternalFolder mappings on the source provider, using a separate DbContext so provisioning SaveChanges cannot persist staged logical moves early. Existing ZIP storage names are preserved. Ordinary physical folders use the conflict-resolved logical name when relocated; preexisting GUID-based folder names can therefore become display names while retaining their IDs/mappings.
6. The planner SHALL compare physical children with the registered logical subtree. Registered files left elsewhere by earlier metadata-only moves are aligned to their logical folder before the root is relocated. Unknown/unrelated physical children, shared physical mappings, cycles and objects outside the current drive root SHALL block relocation with a discrepancy code. No broad or automatic cleanup of existing cloud data is authorized.
7. Active/unsettled upload sessions in the tenant SHALL drain before moving. A previously issued provider upload URL can bypass API writer locks, so serializing requests alone is insufficient.

## Implementation and boundaries

- MoveFileCommandHandler and MoveFolderCommandHandler use IPhysicalFirstMoveService. They recheck management authority, handover locks and source versions before staging logical changes. The old access-mutation MoveFolder route remains retired.
- PhysicalFirstMoveService in Infrastructure resolves SQL mappings and calls IStorageTreeOperations. GoogleDriveStorageService implements inspection, paginated child listing and prechecked stable-ID parent changes. It uses Drive API v3 files.get, files.list and files.update with supportsAllDrives; files.list also includes all drives. Parent updates use addParents/removeParents only when the parent actually changes. No copy, delete, upload, download or ZIP extraction occurs during relocation.
- Execution currently supports GoogleDrive providers only. If a participating provider lacks this implementation (including OneDrive/S3/Local), the ordinary move fails explicitly instead of silently updating SQL. Cross-account storage migration is retired and has no active API or worker. Offboarding/handover still uses its separate lifecycle relocation service; this change does not rewrite that business workflow.
- Planning is bounded to 10,000 subtree folders/physical objects, 100 providers, and 128 ancestry levels. The read-only report requires existing mappings; it reports STORAGE_MAPPING_MISSING instead of creating folders. An execution can create those missing mappings.

## Durable operation and concurrency

Migration `20261205045629_PhysicalFirstStorageMoves` adds StorageMoveOperations and its indexes. Each record holds tenant/actor/resource/destination IDs, request key, state, safe error code and a JSON compensation plan containing provider/object IDs and actual original/destination parents/names. No credentials, sessions or download URLs are stored.

State progression:

```text
Preparing -> Moving -> Completed
     |          |
     +----------+-> Recovering -> RolledBack
                         |
                         +-> RecoveryRequired -> Recovering (retry)
```

All physical steps are persisted before relocation. Completed, logical placement and permission outbox messages are saved in the same SaveChanges transaction. A failed/lost commit acknowledgement is checked through a fresh DbContext before compensation. A cancelled request leaves its journal to the recovery worker; it does not start concurrent rollback after losing the request's writer lease. Recovery reverses recorded steps in reverse order, inspects current parents to resolve lost acknowledgements, and refuses to overwrite a third-party remote parent/name conflict. Existing source containers are not deleted. Provisioned empty containers remain mapped for reuse.

The existing MySQL StorageOperationGate is reused. Ordinary move requests take its exclusive fence for the whole request, including provider calls; other mutating API requests and the already-fenced background writers use the shared fence. This is deliberately conservative: one ordinary move temporarily serializes storage writers across the deployment, not just one subtree. It is a correctness-first tradeoff, not a claim of per-resource concurrency. Unfinished move records prevent new normal writers and storage-migration transitions from proceeding, even after a crash releases the SQL lease. Security/identity projection workers continue operating; move completion revalidates the live actor/session context, generation, user/session/identity versions and scope versions.

StorageMoveRecoveryWorker checks every ten seconds and acquires the exclusive recovery fence, with a five-minute iteration deadline. It compensates unfinished operations after the original request exits or the process restarts. Recovery can run despite migration maintenance, avoiding a deadlock in which the unfinished journal also blocks the migration worker. Startup initialization skips seeding/recalculation while a journal requires recovery, allowing the recovery worker to start.

If rollback remains impossible, RecoveryRequired stays visible and conflicting writers remain blocked. Do not force a journal to Completed/RolledBack to bypass the fence; inspect the recorded parents and actual remote objects, restore/resolve the discrepancy, then let recovery retry. This broad writer block is operationally significant and must be monitored.

## HTTP and UI

- Existing POST /api/files/{id}/move and POST /api/folders/{id}/move accept an optional Idempotency-Key. The existing frontend interceptor already supplies one. A completed key is replayable only for the same resource/type/destination and while its logical result is still current; conflicting/reused/superseded results fail explicitly. A rolled-back key does not silently start a new operation.
- Success remains synchronous and uses the existing response shape, after remote acknowledgement and SQL commit. No pending-operation polling contract is introduced for these endpoints.
- Failures after operation creation return HTTP 409 with code STORAGE_MOVE_ROLLED_BACK or STORAGE_MOVE_RECOVERY_REQUIRED and operationId. Provider exception details/credentials are not disclosed. Maintenance conflicts also return 409.
- GET /api/storage-moves returns the actor's latest 50 operation summaries in their authenticated tenant. GET /api/storage-moves/{id} returns that actor's operation or 404. Summaries expose states/error codes, not compensation object keys.
- GET /api/storage-moves/report?resourceId=...&isFolder=...&destinationId=... is a read-only management-authorized discrepancy preflight. It never provisions, moves or repairs objects. Reports are advisory because remote state can change after inspection.
- MoveFolderModal waits for the asynchronous onMove callback, displays progress, disables duplicate confirmation/navigation/close, and does not claim success before completion. The folder request timeout is 180 seconds. Network/timeout errors explicitly say the outcome is unconfirmed and require refreshing/checking status before retrying.

## Limits and acceptance

The application fence coordinates application writers, not people or third-party tools modifying Google Drive directly. Keep managed cloud storage private to the application and avoid external tree changes during moves. Google-native restrictions (for example folder moves between My Drive and shared drives) are not bypassed; ordinary moves remain within the mapped logical drive.

Apply this migration and the subsequent PartialTreePreOperationConsistency migration before starting updated API replicas/workers: the writer gate now reads StorageMoveOperations. A mixed old/new deployment is unsafe because old instances do not observe the move fence. Drain writers, apply the reviewed migration, then start all updated instances. Do not downgrade/drop the journal while any operation is unfinished.

This implementation was not exercised against user data or live Google Drive. Docker was unavailable during local validation, so real MySQL lock/recovery and migration application acceptance remain required. See [implementation record and verification](IMPLEMENTATION.md).
