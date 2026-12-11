# Folder upload batching correction

Date: 2026-12-10 (Asia/Saigon). Status: implemented locally.

## Request and scope

The user explicitly requested: "Fix the folder upload batching so the whole folder is uploaded as one ZIP with its structure preserved, and update the SDD."

The reported case was DepartmentAdmin private storage, two small .txt files, POST /api/files/packages returning HTTP 500. Investigation confirmed a frontend batching defect but did not establish the production exception behind the empty 500. This implementation corrects that confirmed defect; it does not claim to resolve the unknown production infrastructure/server failure without its exception log.

## Cause and execution

useDriveBatchUpload previously iterated preparedItems and invoked uploadSelection([item.file], directories, ...) separately for every new file. A two-file folder generated two package requests, each retaining the same logical folder root but containing only one member. The router could not see aggregate size/count, so package/tree selection also happened at the wrong scope.

The same hook fed folder members into the flat-file conflict resolver. That resolver compares basenames with existing top-level files and can rebuild a File without webkitRelativePath when keeping both; choosing replace could target an unrelated top-level file. Folder contents are virtual members of the uploaded package, not independently replaceable sibling files.

Execution:

1. Keep replacement items on the existing individual replacement path, including the apply-retention-on-replace choice.
2. Send all new items to uploadSelection in one call. For bounded folder selections this yields one multipart request and one backend-generated ZIP. Flat new-file batches are also routed as a complete selection.
3. Preserve original File objects and relative paths. Pass explicit directories once, including directory-only selections. webkitdirectory callers can only supply directories represented by files; empty directories require an explicit directory enumeration from the caller.
4. Folder selections skip the flat-basename conflict resolver. Existing backend logical package auto-renaming handles package-name collisions; archive member paths remain unchanged. Flat-file selections continue to use the existing replace/keep-both modal.
5. Carry folderId, drive, departmentId and retentionDays through the upload adapter. Report per-member progress as a proportional share of package progress using each member's size. Complete/error every registered member task together for a bounded package. Count successful/failed members truthfully; directory-only completion has its own success text. Cancellation sends nothing and resets inputs.

UserPortal and DepartmentFilesView both use this hook, covering Employee and DepartmentAdmin entry points. No backend source, schema, migration, quota/security rule or storage provider implementation changed. The existing API builder compresses with Fastest and indexes the full manifest. Google Drive holds one ZIP object for a bounded package; its member directories are virtual database metadata, not separate physical provider folders. Existing download/extraction and package ACL behavior remain.

## Existing limits

This fix retains the existing 100 MiB original/final bounded ZIP limits, file/node/path validation and routing policy. Oversized selections still use the existing folder-tree/large-file fallback with ZIP payloads; it is not an arbitrary-size single-folder ZIP implementation. Final compression overhead or unsupported content can still cause the server to reject a selection. No raw-upload fallback or raised limit was introduced.

## Verification

- 19 frontend tests passed across fileUpload (13), driveApi.upload (1) and FileConflictModal (5). Regression coverage includes the DepartmentAdmin/Employee private and shared target compositions, one request for two nested files, Unicode paths, same basenames in different folders, explicit empty directories, directory-only packages, scope/retention fields, cancellation, package failure, proportional progress, separate replacements and aggregate oversized routing. The multipart adapter test inspects the real FormData construction.
- Both Node routing/selection regression scripts passed: tests/large-upload-routing.mjs and tests/large-upload-selection.mjs.
- 28 existing backend ArchiveTransferTests, UploadScopeContractTests and UploadFlowTests passed, covering ZIP structure/manifest, range extraction, scope and upload persistence including MinIO.
- npm.cmd run lint passed. Production build to a temporary output directory passed with the existing large-chunk advisory. Targeted git diff --check passed.

No production upload, live account, database or cloud object was modified. No deployment or commit/push was performed. After deploying the frontend, the reported two-file folder should produce one package request; a remaining 500 requires the API exception log and is a separate investigation.
