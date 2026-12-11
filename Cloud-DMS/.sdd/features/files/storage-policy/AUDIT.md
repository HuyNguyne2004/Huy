# File edit/preview and ZIP-only storage audit

Date: 2026-11-26 (Asia/Saigon). Product boundary: [SPEC.md](SPEC.md).

> Historical pre-refactor inventory. The subsequent authorized implementation and validation are recorded in [EXECUTION.md](EXECUTION.md). Paths and gaps below describe the code before that refactor.

## Scope and evidence limits

Read-only static scan of both Git repositories: backend Cloud-DMS (`src`, `services`, `deploy`, relevant tests and SDD) and sibling Cloud-DMS-FE (active `src`, upload/download services, portal callers, API helpers and tests; auxiliary legacy folders inventoried separately). Searches covered preview/viewers, inline/stream/text reads, Editor/CanWrite permissions, replacement/overwrite routes, content-editing libraries and archive/raw ingestion.

No production configuration, secrets, database rows or cloud objects were inspected. "Wired" below means registered routes/services or current component call sites, not proof of a successful live request. Default values are from source classes, not running configuration. No source, dependency, configuration or database changes were made. No build/runtime tests were needed for this documentation-only task; formatting/link checks are recorded at the end.

Backend paths below are relative to Cloud-DMS; frontend paths are relative to sibling Cloud-DMS-FE. Generated output, dependencies and old snapshots are not treated as the active application. This is an inventory of identified capability paths, not proof that no dynamically loaded integration exists anywhere.

## Findings

### A1 — High: active large uploads bypass ZIP packaging

- FE `src/services/upload/large/uploadRouting.ts:1,75,113`: threshold 104857600 bytes (100 MiB); a larger single file uses `large-single`; folder/batch plans can split into tree items with route `large`.
- FE `src/services/upload/large/uploadSelection.ts:164,209`: those routes call `enqueueLarge` with the original File.
- FE `src/services/upload/large/UploadManagerContext.tsx:214,255,397`: transport/resume metadata explicitly uses `archiveKind: null`.
- BE `src/CleanArchCqrs.Application/Features/Files/Commands/BeginMultipartUpload/MultipartUploadService.cs:138,273,278,777,794`: null ArchiveKind is accepted; storage upload begins as application/octet-stream and publishes a non-archive version.
- Impact: ZIP-only is not an enforced invariant. This is an active new-upload path, not just historical raw-file compatibility. Ordinary small-file transparent ZIP uploads do not prove every upload is ZIP.
- Recommendation: design bounded streaming ZIP/ZIP64 ingestion/resume for large files, or explicitly reject unsupported sizes. Keep resumability, checksum/scan state, quota accounting and range-compatible independent members. Do not buffer multi-GiB originals in the existing small-file browser ZIP builder or silently fall back to raw bytes.

### A2 — High: submission and replacement routes can store raw payloads

- BE `src/CleanArchCqrs.API/Controllers/DocumentSubmission/DocumentsController.cs`: POST upload-with-metadata, POST init-submission, completion, and PUT `{id}/replace-file` are still registered.
- BE `Features/DocumentSubmission/Commands/UploadDocumentWithMetadata/UploadDocumentWithMetadataCommandHandler.cs`: forwards the original FileStream into UploadFileCommand without an archive manifest.
- BE `Features/DocumentSubmission/Commands/InitDocumentSubmission/InitDocumentSubmissionCommandHandler.cs:67`: explicitly requests ArchiveKind null.
- BE `Features/DocumentSubmission/Commands/ReplaceDocumentFile/ReplaceDocumentFileCommandHandler.cs:135,196,202`: uploads the replacement stream using its original MIME, updates the current storage key and writes a content version. No archive-building/manifest update is present in that handler.
- BE `Controllers/FilesController.cs:87` and `Features/Files/Commands/UploadFile/UploadFileCommandHandler.cs:337,411`: standard/raw API ingestion also retains a no-manifest path. The dedicated ArchiveTransfersController is ZIP-capable, but callers are not universally forced through it.
- FE `src/features/document-submission/components/DocumentContextMenu.tsx:291`, `ReplaceDocumentFileModal.tsx:61`, `api/documentApi.ts:136`: an active context-menu action sends a selected original File to PUT `/documents/{id}/replace-file` as multipart data.
- Impact: metadata submission/replacement can violate ZIP-only even for small files. Replacing an archive-backed file through the raw handler also needs a consistency review: the new bytes/content version can disagree with retained ArchiveKind/member metadata. That risk is inferred from the missing archive update, not a reproduced live failure.
- Recommendation: route every accepted submission/replacement through a common ZIP-aware ingestion contract and publish bytes, version and manifest consistently. Keep the decision to allow upload replacement separate from the prohibition on an online editor. Do not convert/delete existing objects during cleanup without an approved migration.

### A3 — High: backend preview, extracted-text and inline/media APIs remain wired

- BE `src/CleanArchCqrs.API/Controllers/FilesController.cs:51,61,71,576`: POST/GET `/api/files/{id}/preview`, GET `/api/files/{id}/text`, GET `/api/files/{id}/read-access` remain registered.
- Application: `Features/Files/Commands/RequestFilePreview/`, `Queries/GetFilePreview/`, `Queries/GetFileText/`, `Queries/GetFileReadAccess/` remain implemented.
- `GetFileReadAccessQuery.cs:24`: accepts download, inline and stream. It has MIME allowlists for PDF/images/text and audio/video, subject to ACL, current clean version, origin and S3 capability checks.
- BE `Infrastructure/Preview/PreviewProvider.cs:21`: PDF/image/plain-text preview obtains an inline read URL. This branch executes before the Office-converter enabled check.
- `Infrastructure/Services/Storage/ObjectReadUrlService.cs` accepts the three purposes; `S3StorageService.cs:310` selects attachment only for download and inline for other purposes.
- Impact: hiding frontend buttons or disabling Office conversion is insufficient. Proper ZIP versions generally fail the old raw-MIME preview allowlists; that is not an explicit product-level disable, and raw/legacy paths still exist.
- Recommendation: explicitly withdraw user preview/text/inline/media access at the API boundary, then retire its unused handlers/adapters. Preserve authorized attachment downloads, internal range reads, security scans and server-side indexing. Decide HTTP compatibility responses before implementation.

### A4 — High/conditional: preview worker/converter can create raw PDFs remotely

- BE `Infrastructure/DependencyInjection/DependencyInjection.cs:94-105`: preview provider, processor, converter client, cursor protector and options remain registered.
- `Infrastructure/Preview/PreviewProvider.cs:60,64,83`: creates `previews/...pdf` artifact intents, enqueues PreviewRequested and signs an inline PDF URL.
- `Infrastructure/Workers/DocumentIndexWorker.cs:94`: dispatches PreviewRequested to PreviewJobProcessor; the processor calls the converter and writes the PDF through PutPrivateArtifactAsync (`PreviewJobProcessor.cs:89-90`).
- `Domain/Entities/FilePreviewArtifact.cs`, AppDbContext/configuration and reconciliation/cleanup references remain.
- `Infrastructure/Preview/PreviewOptions.cs`: Enabled defaults to false for Office conversion; it is not a global preview kill switch. The installed runtime value was not inspected.
- `services/preview/server.py`, `deploy/preview/Dockerfile`, `deploy/compose.search-read.yml:91`: Python/LibreOffice converter and optional preview deployment profile remain. Compose contains wiring to the converter; its configured secrets were not read.
- Impact: when configured and supplied readable supported source content, this pipeline can create non-ZIP PDF artifacts. Existing stored artifacts were not inventoried.
- Recommendation: stop new artifact generation first. Keep safe cleanup/accounting for old artifacts until an explicit inventory/retention plan is accepted; do not simply drop tables or remove purge code.

### A5 — Medium: full frontend viewer remains, but no active JSX mount was found

- FE `src/features/user/components/FilePreviewModal.tsx:60,89,260,266`: calls getFilePreview/getFileText, polls preview state, renders images/iframe and an extracted-text tab.
- `src/features/user/api/driveApi.ts:411,439,445`: preview GET/POST and text API helpers remain; `types/drive.types.ts` retains PreviewResult, FileTextResult and previewUrl.
- `components/index.ts` exports FilePreviewModal and UserPortal imports it, but searching current active src found no `<FilePreviewModal ...>` mount. Its API-helper consumers were confined to the orphaned viewer component in the inspected source.
- Current UserPortal, DepartmentFilesView and DepartmentSharedFilesView open ArchiveBrowser for packages and use download handlers for ordinary files. This compliant archive-tree behavior must not be mistaken for file-content preview.
- Recommendation: remove the orphan viewer/helpers/types after checking exports/tests, without deleting ArchiveBrowser, metadata details or member-download handlers.

### A6 — Medium: active labels and callback names still advertise preview/editing

- FE `src/features/document-submission/components/DocumentContextMenu.tsx:240-248`: active menu says "Mở / Xem trước"; caller callbacks generally lead to archive browsing/download.
- `src/features/user/views/SharedFilesView.tsx:591,694`, `components/SharedFolderBrowser.tsx:156`: preview-labelled actions/tooltips remain.
- `DriveView`, `DepartmentFilesView`, SharedByMeView and portal state use onOpenFilePreview/onOpenPreview/previewFile names; several "A4 preview" card comments describe decorative/list content rather than an actual viewer.
- FE ShareModal and recipient/permissions displays still offer Editor/"Chỉnh sửa"/"Người chỉnh sửa". Backend ShareFileCommand maps Editor to CanWrite and ResourceRole.Editor; these are authorization capabilities, not evidence of a content editor.
- Recommendation: align visible actions with "Open archive", "Download" or "View metadata". Review the intended meaning of Editor/CanWrite separately; do not silently revoke grants, remove all file.update rights, or turn metadata/rename operations into forbidden content edits.

### A7 — Review: search snippets can show extracted source content on cards

- BE `Features/Files/Queries/SearchFiles/SearchCandidateReader.cs:91-104`: snippets can come from FileTextChunks, with a metadata-abstract fallback.
- FE `src/features/user/api/driveApi.ts:240-245` maps hit.snippet to contentSnippet; `views/DriveView.tsx:1101` and department `DepartmentFilesView.tsx:1724` display it on cards.
- This is a wired content-excerpt surface when stored extracted text exists, not a full PDF/Office viewer. A manually entered metadata abstract is a different data source and remains metadata.
- Recommendation: explicitly settle whether search snippets must be metadata-only under the no-preview rule. Do not remove search or malware/indexing extractors wholesale. No behavior was changed by this audit.

### A8 — No online content-editor integration found in the active source scan

No concrete in-browser content editor/save workflow or OnlyOffice/Collabora/WOPI/Monaco/CKEditor/TinyMCE/Quill/contenteditable integration was found in the inspected active FE/BE source. This is a negative static-search result, not a guarantee about externally configured services.

The concrete writable features found are file replacement/overwrite, descriptive metadata editing, renaming/moving, retention changes and permission administration. `EditDocumentMetadataModal` and PUT `/documents/{id}/metadata` change database descriptions, not document bytes. Replacement is an upload operation, currently with the ZIP issue in A2. Neither is proof of an online Word/PDF editor.

## What should remain distinguishable and supported

- ArchiveBrowser and ArchiveMembers virtual trees; original member download and local extraction.
- File/document metadata details and existing authorized metadata/filename/retention/permission management.
- Attachment downloads, provider byte ranges and integrity/security checks.
- Private storage cleanup for existing artifacts/retained versions, even after new preview generation is retired.
- Avatar images, chart SVG/text, modal form footers and list-only "preview" wording are not document-content viewers.

## Documentation updated and reconciliation boundary

Added the canonical product policy and this audit. Updated files/user master specifications, archive transfers, preview and get-text specifications/contexts, read-access, upload/download, document submission and sharing SDD entry points. Replaced the user master preview use case with metadata/archive/download behavior. Marked old preview goals as historical rather than erasing implementation history. Historical .superpowers reports and readonly ARCHITECTURE.md/SECURITY.md still describe existing machinery; they are not claims that the new product decision is implemented.

## Recommended follow-up order — implementation not performed

1. Agree endpoint withdrawal and search-snippet scope; preserve download contracts.
2. Close all raw upload/submission/replacement gaps, including large-file ZIP streaming/resume design.
3. Disable/retire reachable preview/text/inline/media APIs and new converter artifact generation.
4. Remove orphaned frontend viewers/API helpers and relabel active archive/download/metadata actions.
5. Review legacy Editor meaning, version-manifest consistency, and historical raw/artifact inventory without destructive automatic conversion.
6. Update preview/converter/read-access/large-upload regression expectations and verify all portals, routes, storage providers and direct API clients. Existing tests describing preview success are historical behavior and will need explicit revision with implementation.

Validation for this task: static source/call-site review, SDD reference checks and `git diff --check`. No runtime tests were run and no production object format was verified. Cleanup implementation remains PENDING HUMAN REVIEW; the user authorized this documentation/audit only.
