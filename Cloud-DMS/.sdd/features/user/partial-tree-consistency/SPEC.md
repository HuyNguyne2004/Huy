> Revision 2026-12-06: provider-to-provider transfers are retired. The shared writer fence is now StorageOperationGate (StorageOperations), with StorageOperationMaintenanceMiddleware. Apply RetireStorageProviderTransfers before running this version; it renames the fence table and removes dedicated transfer data/models. See [retirement record](../../system-admin/migrate-storage-provider/RETIREMENT.md). Ordinary moves and recorded recovery retain their previous behavior.

# Partial-tree storage consistency

Date: 2026-12-05 (Asia/Saigon). The user accepted implementation in this chat and explicitly limited consistency checks to **before operations**, excluded post-mutation verification and periodic background scanning, and retained failure recovery. This document supersedes conflicting details in [physical-first moves](../physical-first-moves/SPEC.md).

## Business contract

1. The SQL folder tree is the application's logical namespace. Google providers need only the branches holding their assigned ZIP objects or an ordinary folder's physical home. Do not mirror all tenants, departments or subtrees to every provider. Follow the organizational roles in [shared context](../../../shared_context.md#storage-folder-hierarchy-and-sharing-contract).
   The department's direct children are the DepartmentAdmin personal root, Kho chung and Employee personal roots, all siblings. Partial-tree placement may omit unused sibling branches on an account; it never changes the parent of a branch that exists. Handover content belongs inside the shared root and does not turn the DepartmentAdmin personal root into a department container.
2. A newly created ordinary folder, including an empty folder, SHALL have a real Google folder before it becomes available. Choose an active, writable Google provider eligible through the drive's quota allocations (department allocation fallback when no drive allocation exists). Prefer an eligible provider with an immediate parent/root mapping; break ties by provider ID. Record that choice for retries. This creates one initial home and consumes no file-byte quota; later uploads can materialize another required branch on their selected provider.
3. An active ZIP FileEntry SHALL reference its real provider/object ID beneath the mapped logical parent. Retained, undeleted content versions also participate in relocation. ArchiveMember rows describe entries **inside** a ZIP; they SHALL NOT become independent remote files/folders. Sharing grants read/download access to original IDs and creates no physical copies. Preview/editing remains unsupported.
4. Before using an existing cached Google folder mapping, resolve/check its ancestor path, inspect the mapped object's existence/type and compare its parent ID. Reject missing objects, wrong parents, cycles and ownership inconsistencies. A missing mapping can be provisioned; an existing mapping to missing/misplaced data is not silently replaced. Provider errors fail closed. Configured `root` aliases are resolved before parent comparison. Structural IDs define the path; physical ZIP names and legacy GUID folder names need not equal display names.
5. Create, upload destination resolution, ordinary move, folder rename and restore/rescue placement SHALL use the shared path services. Source file checks also precede file rename/lifecycle mutations. Physical relocation SHALL finish with a successful provider acknowledgement before committing the new ordinary logical placement. Folder moves operate only on relevant provider branches, including existing empty-folder homes.
6. **Do not perform cloud reads to verify a mutation after its success response. Do not schedule scans of healthy resources or whole Google Drives.** A later user operation may inspect the resource as its own precondition. Existing authorization revalidation, database commit-outcome checks and ZIP content-integrity validation are retained; they are not post-mutation folder-tree reconciliation.
7. A consistency check cannot promise continuous correctness or recreate deleted bytes. The application owns the remote tree; users do not manipulate Google Drive directly. An outage or unexpected discrepancy can block the operation. Repair involving unknown objects or missing bytes requires diagnosis/restoration rather than fabrication from SQL metadata.

## Durable failure recovery

StorageMoveOperations.Kind distinguishes:

- `Move`: write-ahead relocation/compensation plan. Commit logical placement, permission outbox and Completed together. If the request/commit fails, recover by compensating recorded steps; inspect before each recovery action to handle lost acknowledgements. No GET is added after a successful recovery mutation.
- `ProvisionFolder`: persist a pending folder and chosen provider before remote creation. On success, clear IsStoragePending and mark Completed. A lost create response is retried with the existing idempotent folder-creation lookup. Handover-created container/path folders stage these records in their caller's transaction and are completed through targeted recovery after commit.
- `AlignPlacement`: an existing lifecycle/handover relocation failed after the lifecycle metadata transition. Mark the resource unavailable and record an explicit retry. Recovery aligns that resource and its retained objects to its committed logical path, then clears pending. A legacy folder without any mapping can receive its first home. A mapped object that has disappeared remains an error. This is forward recovery for lifecycle handovers, distinct from compensation of an ordinary move.

Pending folders/files are filtered from normal queries and ACL evaluation; shared-file queries also suppress descendants of a pending folder. Pending metadata is a recovery record, not a claim that usable cloud content exists.

The existing StorageMoveRecoveryWorker polls **unfinished database journals only** every ten seconds. It never discovers discrepancies by enumerating healthy folders or drives. It takes the exclusive recovery fence, retries recorded work, and retains the journal/fence when recovery fails. Ordinary writers and storage migration transitions stay blocked while an unfinished journal exists. This deployment-wide availability tradeoff is deliberate; do not force journal completion to bypass it.

## Existing data and explicit bootstrap

Schema migration alone does not create Google folders or repair historical placements. Use explicit, authorized requests when onboarding legacy metadata:

- `GET /api/storage-moves/folder-gaps`: personal-drive metadata-only report, at most 100 missing-home/pending rows; no cloud requests.
- `POST /api/folders/{id}/ensure-storage`: management-authorized path precheck/provisioning for one folder.
- `POST /api/folders/ensure-drive-storage?drive=personal|shared&departmentId=...&page=1`: explicit management-authorized bootstrap, 100 ordinary folders per page in ID order. Repeat pages until fewer than 100 are returned. Existing mappings are checked before use; a discrepancy stops the request. No scheduled bootstrap exists.

Existing folder moves/renames/restores also ensure the source home before relocation. These endpoints do not grant new sharing rights or expose Google credentials. There is no new frontend button or background scan feature. Provider deletion is rejected while file objects, folder mappings, live versions, quotas or uploads still reference it; referenced mappings must be retired/migrated deliberately.

## Deployment and boundaries

Apply `20261205045629_PhysicalFirstStorageMoves` followed by `20261205070741_PartialTreePreOperationConsistency` before running updated API/worker instances. The latter adds journal Kind and pending flags to Folders/FileEntries. Drain writers and avoid mixed old/new replicas. Neither migration has been applied to a user database by this task.

Google Drive is the implemented tree-operation provider. Other storage types are not silently treated as compliant. Legacy non-tree adapters retain their existing cached-folder behavior; this contract does not certify them. Cross-provider/account storage migration is retired. This task does not copy missing bytes or run automatic live data repair.

## Action record

Authorization: user's explicit acceptance of the revised plan and instruction to execute/update SDD. Scope: local backend path/provisioning/recovery integration, schema migration files, tests and SDD. No dependency, secret/configuration edit, live cloud mutation, user-database migration, commit/push or deployment. See [implementation and validation](IMPLEMENTATION.md) for observed evidence and limitations.
