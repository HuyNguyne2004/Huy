# ZIP-only storage refactor execution

Date: 2026-11-26 (Asia/Saigon). Repositories: Cloud-DMS and sibling Cloud-DMS-FE. Authority: the user explicitly requested applying the audit findings to refactor/remove mismatches, including large files. Product contract: [SPEC.md](SPEC.md). The preceding [AUDIT.md](AUDIT.md) remains historical evidence.

## Plan and completed changes

1. Enforce ZIP-only ingestion at common upload/session boundaries. Standard server single-file and metadata-document uploads are packaged through ZipPackageBuilder using Fastest; bounded API/package input and output limits remain 100 MiB. No new raw large-upload exception is permitted.
2. Prepare large originals in the browser with deterministic Store ZIP/ZIP64. CRC preparation reads at most 1 MiB at once; native File/Blob composition references the original file plus small headers rather than creating a whole-file ArrayBuffer. Preparation can be cancelled. Native browser disk/memory implementation and practical size limits still require live acceptance. A CRC prepass adds a local file read before network transfer; Store can slightly increase size.
3. Begin/resume transfers use physical ZIP sizes and existing checksums, provider protocols, quota reservation, locks and completion ownership. IndexedDB stores original metadata/fingerprint, ZIP format version and ZIP fingerprint. Reselecting the original deterministically rebuilds the archive; mismatched files and old raw-session resume are rejected. Old pending raw sessions must be cancelled/restarted. Near the bounded single-file ceiling the frontend reserves 4 KiB for ZIP headers and selects the large ZIP route.
4. Before direct publication, ZipManifestReader uses range reads to validate ZIP/ZIP64 end records, central/local metadata, paths/parents, file types/signatures, size limits and payload intervals. It persists ArchiveMembers and original sizes with the content version. Deterministically malformed packages fail and release reservations; cleanup targets the provider-resolved object ID rather than a client hint. Provider cleanup is best effort under the existing recovery lifecycle. Transient failures retain existing completion lease/recovery semantics.
5. Preserve scan state. Structural/signature validation is not an antivirus scan or whole-object hash certification. Small Pending packages retain the existing scanner worker. Large TooLargeToScan files retain tenant opt-in, explicit download acknowledgement and audit checks; they are never marked Clean just for being ZIP. Archive tree reads are metadata-only and remain permission-gated.
6. Stream original single files and selected members using ticket-bound range extraction with size/CRC verification, without whole-archive server download/extraction or a multi-GiB browser XHR Blob. Tickets bind tenant, session/user, package/version and selected member; permission/content identity is rechecked before returning the stream. Whole folder/batch attachment downloads retain ZIP filenames. Bounded small packages retain existing optional local extraction.
7. Route replacement uploads through ZIP versioned sessions and derive their destination from the existing file. Reject an explicitly conflicting destination. The old raw PUT documents/{id}/replace-file endpoint returns 410 ZIP_REPLACEMENT_REQUIRES_UPLOAD_SESSION. Pausing a replacement does not report successful replacement. Metadata editing remains supported.
8. Retire online content viewing: preview/text endpoints return 410 CONTENT_VIEWER_REMOVED; inline/stream read-access requests are rejected. Remove preview handlers/providers/converter/cursor/UI/helpers/types, PDF conversion source/container, DI registration and deployment-template wiring. Historical PreviewRequested jobs are acknowledged without generating artifacts. Search snippets use descriptive metadata instead of extracted content. Rename active preview action labels/callbacks to open/download terminology.
9. Preserve historical artifact entities, migrations and deletion/accounting paths, file metadata editing, sharing, retention, internal scanning/indexing and storage migration integrity. No schema changes, database/cloud mutation, raw-object conversion, commit, push or deployment was performed. No dependency manifests or secrets were changed.

## Main implementation locations

Backend:
- src/CleanArchCqrs.Application/Features/Files/Commands/UploadFile/UploadFileCommandHandler.cs
- src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs
- src/CleanArchCqrs.Infrastructure/Archives/ZipManifestReader.cs and ZipRangeExtractor.cs
- src/CleanArchCqrs.Application/Features/Files/Downloads/CreateDownloadLinkCommand.cs
- src/CleanArchCqrs.Application/Features/Files/Archives/ArchiveCommands.cs
- src/CleanArchCqrs.API/Controllers/FilesController.cs and DocumentSubmission/DocumentsController.cs

Frontend (paths relative to Cloud-DMS-FE):
- src/services/upload/large/storageZip64.ts and UploadManagerContext.tsx
- src/features/document-submission/components/DocumentSubmissionModal.tsx and ReplaceDocumentFileModal.tsx
- src/features/user/api/driveApi.ts and src/services/download/linkDownload.ts

## Verification

All checks below passed locally after the implementation. Existing compiler warnings and the frontend large-bundle warning remain.

| Check | Result |
| --- | --- |
| dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --verbosity normal | 1062 passed, 7 skipped, 0 failed |
| dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --no-restore --verbosity quiet | 131 passed, 0 failed |
| dotnet build tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --no-restore --verbosity quiet | Build passed; integration services/tests were not launched |
| npm.cmd run lint (frontend) | Passed |
| npm.cmd test (frontend) | 141 passed across 21 files |
| npm.cmd run build -- --outDir %TEMP%/clouddms-zip-build-fe | Passed; build output outside repository |
| node tests/link-download.mjs | Passed |
| node tests/large-file-uploader.mjs | Passed |
| node tests/storage-compression.mjs | Passed |
| node tests/large-upload-routing.mjs | Passed |
| node tests/large-upload-resume.mjs | Passed |
| node tests/large-upload-selection.mjs | Passed |
| PowerShell parser: scripts/dev/start.ps1 | Passed |
| docker compose config --no-interpolate --no-env-resolution --quiet, search-read and local+dev compositions, with an empty temporary env file | Passed; no secret/environment resolution, no containers launched |
| git diff --check (both repositories) | Passed |

Coverage includes actual bounded Store/Deflate payload roundtrips and CRC, whole-file ArrayBuffer refusal, bounded CRC slices and cancellation, deterministic resume bytes, a 5 GiB ZIP64 layout without allocating its payload, sparse 5 GiB backend manifest reads under 70 KiB, raw/executable ZIP rejection, malformed completion quota/object cleanup, server ZIP bytes and manifest publication, member-ticket isolation, unscanned acknowledgement/policy and retired viewer responses. Isolated multipart lifecycle fixtures use a mocked manifest reader; separate real-reader fixtures verify the format. A sparse/layout test is not a real 5 GiB upload.

## Deployment and remaining acceptance

- Restart the API and frontend together; older direct clients sending null ArchiveKind/raw bytes must be updated. Remove obsolete preview services from running deployments using normal operator procedures; this task only changes templates and never stops/deletes deployed resources.
- On the actual supported browser and Google Drive/OneDrive/S3 test accounts, upload/download files over 100 MiB and over 4 GiB. Compare original/downloaded SHA-256, inspect ZIP MIME/physical bytes, interrupt/reselect/resume, cancel during preparation/upload and exercise replacement versions in nested personal/shared destinations. Keep configured physical size/quota headroom for ZIP overhead.
- Repeat shared file/folder and selected-member downloads with permission revocation, cross-tenant denial and TenantAdmin exclusions. Test TooLargeToScan acknowledgement and tenant policy disabled; scanner services must remain configured for small uploads.
- Large folder/batch selections retain the existing ordinary-folder tree decomposition, storing each file as its own ZIP. They do not become one multi-GiB combined folder ZIP in this refactor. The bounded combined-package builder remains 100 MiB and rejects unsupported packages rather than storing raw bytes. Local direct upload/replacement remains unsupported by the existing provider capability boundary.
- Existing raw/null-ArchiveKind objects, retained raw versions and preview artifacts are not converted/deleted. Their existing authorized download, storage-migration and cleanup/accounting compatibility remains. A separate approved inventory/migration is required to make all historical remote objects ZIP.
- Integrity errors detected after response headers can terminate a stream rather than return JSON. Already-started downloads retain the project's existing revocation limits. No live end-to-end cloud transfer, browser memory profile or production configuration was certified by these local checks.

## Review record

AI recommendation: review the implementation diff and complete live acceptance before deployment. Human implementation authorization is recorded in SPEC.md; final acceptance has not been supplied and no reviewer identity is fabricated.
