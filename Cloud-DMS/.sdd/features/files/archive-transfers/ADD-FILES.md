# Add files to uploaded folders

## Approved scope and action record

Human request (2026-12-11): "I accept the plan. Execute it to let users add files to uploaded folders, keep ZIP storage, existing permissions and quota accounting, add regression tests, and update the SDD."

Implementation boundary: archive upload/update application use case, ZIP infrastructure, durable update persistence/worker, additive migration, explorer upload controls/API, regression tests and this SDD. No deployment, production database changes, previews, online editing, member sharing, periodic drive scans or post-mutation verification.

## Contract

- WHEN an authorized owner/department manager adds files at a package directory, the system SHALL stage a ZIP, enqueue a durable update, and retain the current package until successful publication.
- The root FileEntry ID, name, location, owner, shares and retention SHALL remain unchanged. Members SHALL be indexed against the new DocumentVersion.
- A virtual path SHALL never be treated as a database FolderId. Destinations must exist in the expected version. Conflicts SHALL support keep-both, skip and explicitly requested replacement; directory/file collisions SHALL fail.
- Upload and file-update permissions, current session, tenant, drive ownership/department-manager rules and lifecycle SHALL be checked before storage reads and again before publication. A share grant alone SHALL NOT allow additions.
- Quota SHALL use the compressed size delta on the existing allocation and ancestor counters. OriginalSizeBytes is display metadata. Temporary staging and retained old ZIP bytes SHALL remain separately accounted until physical cleanup.
- Rebuilds SHALL use standard ZIP Store/Fastest, bounded memory and temporary ZIP output; selective downloads retain the existing range-only extractor. No raw-file fallback.
- Publication SHALL atomically persist the content pointer, version, manifest, quota, search outbox and audit. Expected-version/location/lease checks SHALL reject concurrent changes. Failed/interrupted updates SHALL leave the previous package intact; intent-based cleanup SHALL be retryable and release reservations exactly once.

## Implemented API and UI

- `GET /api/files/{id}/archive/upload-context`: current document version, `canUpload` and configured maximum bytes. Uses the existing file-read authorization; unavailable permissions fail closed. The frontend does not infer write capability from a share label or an old ownership field.
- `POST /api/files/{id}/archive/files`: multipart `files`, matching `relativePaths`, optional `directories`, `path`, `expectedVersion`, `conflict` (`keepBoth`, `skip`, `replace`) and required `Idempotency-Key`. Returns HTTP 202 with `id`, `status`, `failureCode`, `documentVersion`. This ID is an archive update ID, **not** an authorization coordinator operation ID; do not pass it to the generic authorization-operation polling endpoint.
- `GET /api/files/archive-updates/{id}` and `DELETE` at the same URL: authenticated initiating actor and tenant only; cancellation still requires file-upload policy. Receipts contain no file content, filenames or credentials. Version/reused-key conflicts return 409; invalid package input returns 400.
- `ArchiveBrowser` uses `useArchiveUpload` to render normal file/folder upload controls and duplicate-name choices inside `DriveView`. Paths remain internal package paths. Folder picking retains relative paths and explicit empty directories; drag-and-drop supports file selection. Recipients receive no upload capability. Member rename/delete/move/metadata/share controls remain disabled.
- Progress distinguishes uploading from queued/running ZIP processing; previous contents remain browsable. Ambiguous POST retry retains the same files/path/version/choice/key. Accepted operation IDs are retained in sessionStorage so reopening resumes tracking. Cancellation is durable. Successful publication refreshes the manifest in the current virtual directory and refreshes containing private/shared listings and their quota data callbacks.

## Application, persistence and recovery

- `ArchiveUpdateService` is the application use case; MediatR handlers resolve the authenticated request context. The worker uses only the persisted actor/session IDs and reconstructs a FileAccessContext, then rechecks the live security service. It does not forge an HTTP identity, store JWTs, or bypass Redis readiness.
- Personal ownership requires the existing owner and personal-drive owner. DepartmentShared uses the existing same-department DepartmentAdmin management policy, including historical authorship in handover folders. Read/update/upload permissions remain required. No handover isolation flag or share permission is changed.
- `ArchiveUpdateOperation` records the hashed key/payload, expected version/location/allocation/provider, canonical addition manifest, immutable storage intents, lease, reservations and terminal result. The unique `(TenantId, ActorId, KeyHash)` index prevents duplicate staging reservations. ZIP entry timestamps in the builder are deterministic so a repeated selection produces a stable payload digest.
- Additions are assembled into a temporary ZIP and uploaded to the current provider using a durable intent before queuing. The initial request is still responsible for transferring additions; the expensive existing-package rebuild is performed by the worker. A lost staging acknowledgement can be recovered by the known intent. An incomplete abandoned input expires after 24 hours; it cannot be resumed without the original client bytes. Users can cancel and submit a new selection.
- `ArchiveStagingLease` and `ArchiveUpdateWorker` renew two-minute leases every 25 seconds using separate scopes. Cancellation/lost lease stops work. Expired running jobs can be claimed again. Both the output acknowledgement and final publication are fenced by status/lease; stale workers cannot overwrite the winning output key or publish. The worker polls queued operations every two seconds, not Drive trees.
- Rebuild reads both ZIP central directories and checks the complete manifests before writing. Existing and added members use the existing range extractor with CRC and size checks. The writer streams/recompresses entries using Fastest into a seekable temporary ZIP; it does **not** currently copy compressed records verbatim. Therefore adding a small file to a large package can require reading and recompressing all retained members. RAM is bounded; disk capacity and processing time must cover the new ZIP. Single-file downloads remain range-only and never use this rebuild path.
- The complete new ZIP must pass the existing scanner before publication. A scan failure/unavailable coverage leaves the old version active. This feature does not mark oversized/unscanned content clean or enable previews.
- Publication locks the actor lifecycle and current file row, rechecks live permissions, expected version/location/provider/allocation, locks the job and validates its lease, then saves the next FileContentVersion/ArchiveMembers, pointer/hash/original sizes, compressed quota delta, `DocumentContentChanged` outbox and `ArchiveFilesAdded` audit in one SQL transaction. Retention, root metadata, owner, shares and logical location are preserved. No storage call occurs inside the publication transaction, and tracked mutations are not implicitly retried.
- Provider temporary capacity is reserved before staging. Positive/negative final compressed deltas use the existing UploadQuota allocation/ancestor/user/department/shared/tenant/provider writers and existing quota locks. The previous ZIP becomes retained staging; it is not refunded as if deleted. Known-operation cleanup deletes the addition ZIP/unpublished intent objects, preserves the published output even after later replacements, and transactionally releases each operation's reservation once. Existing old-version cleanup owns its retained reservation. Failed cleanup remains retryable with a delay so one blocked operation does not monopolize a batch.

## Compatibility limits and deployment

- Initial normal package upload retains its 100 MiB builder limit. Additions and rebuild use `Upload:MaxStorageBytes` and `Upload:MaxStagingBytesPerProvider`; the update route has a 270 GiB multipart transport ceiling and existing upload rate limiting. Existing manifest limits (1000 files / 10000 nodes) remain. HTTP proxy, ASP.NET multipart temporary disk and provider capacity must accommodate the selected upload. No new dependency or settings file change is required.
- Only verified, persisted single-ZIP folder/batch content is writable. A normal one-chunk distribution record is supported when it matches the file's provider/allocation/object/size. Pending/MinIO-buffered or composite multi-chunk packages are read-only for additions. Reassigning multiple allocations/providers to one newly written ZIP would require a separate quota-placement/distribution design; do not silently charge the primary allocation or fall back to raw objects. Transparent single-file packages are not converted into folders.
- Existing content version rollback, download and version cleanup paths remain authoritative. This feature neither rewrites historical data nor implements periodic healthy-drive scans/post-mutation verification. Intent discovery is limited to staging/recovery/cleanup for known operations.
- Apply migration **20261211081849_AddArchiveUpdateOperations** before deploying the backend, then deploy the frontend. It creates one operation table and two indexes; no existing table/column is removed. The earlier offboarding migration in the working tree is separate. No live migration, deployment or cloud mutation was performed during implementation.

## Verification record

- Backend archive/range/ZIP, handover sharing and upload permission/security regression selection: **111 passed**, including **28 new archive-update cases**. Uses real ZIP creation, range extraction, standard ZipArchive interoperability and deterministic object/scanner/security doubles. Covers root/nested/shared additions, whole-tree preservation, retained quota, retry/key conflicts, foreign/read-only/legacy-editor denial, cancellation/revocation/scan/version/location failure, lost staging acknowledgement, cleanup refund once, receiver manifest/download, >100 MiB configured assembly, unsafe paths, directory/file collisions and stale-worker acknowledgement fencing.
- Frontend explorer, sharing, DepartmentAdmin private/shared/received views, Employee Kho chung and upload routing: **128 passed across 18 files**, including seven new upload-interaction tests. Type checking and production build passed; Vite retains the existing large-bundle warning. Build output was written outside tracked dist.
- Two real-MySQL regression tests added for concurrent publication/delta-once and late quota failure rolling back all counters/pointer/version/manifest/outbox. Integration project builds. **Not executed:** local Docker engine pipe is unavailable. InMemory tests do not prove SQL transaction rollback/locking; run these MySQL tests in a Docker-enabled test environment before production rollout.
- Final focused backend rerun: **28/28 passed** after the complete-manifest and provider-active checks. Integration/API build: **0 errors, 0 warnings**. `dotnet ef migrations has-pending-model-changes` reports no pending model changes. Offline incremental migration SQL contains exactly one CREATE TABLE and two CREATE INDEX statements, with no ALTER/DROP of existing data. Both repositories' `git diff --check` passed (Git emits existing LF/CRLF normalization notices).
- No live Google Drive/ClamAV/browser upload or production VPS validation is claimed. The remaining runtime blocker is the unavailable local Docker engine for the two MySQL tests.

Verification commands:

```text
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter "FullyQualifiedName~Archive|FullyQualifiedName~Zip|FullyQualifiedName~HandoverFileSharing|FullyQualifiedName~SharedDriveUploadPermission|FullyQualifiedName~FileUploadSecurity"
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter FullyQualifiedName~ArchiveUpdateTests
dotnet build tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --no-restore
npm.cmd test -- src/features/drive src/features/department-admin/views/DepartmentFilesView.test.tsx src/features/department-admin/views/DepartmentSharedFilesView.test.tsx src/features/department-admin/views/SharedStoreView.sharing.test.tsx src/features/user/views/EmployeeSharedStoreView.archive.test.tsx src/features/file-upload/fileUpload.test.tsx
npm.cmd run lint
npm.cmd run build -- --outDir <temporary-build-directory>
```

To run the two pending MySQL tests on an isolated Docker-enabled machine:

```text
dotnet test tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --filter FullyQualifiedName~ArchiveUpdateIntegrationTests
```
