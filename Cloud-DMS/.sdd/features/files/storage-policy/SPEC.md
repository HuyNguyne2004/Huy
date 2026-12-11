# ZIP-only storage and no online file editor/preview

- Feature slug: `file-storage-policy`
- Version: 1.1.0
- Product decision date: 2026-11-26 (Asia/Saigon)
- Authority: the user's explicit instruction that this project does not support editing or previewing file contents online and that files on remote storage are ZIPs.
- Delivery scope: the original documentation/audit task was followed by the user's explicit request to refactor/remove mismatches, including large files. Source, test and non-secret deployment-template changes are now authorized. Existing database/cloud data remains outside remediation scope.
- Implementation status: IMPLEMENTED IN LOCAL CODE. See [EXECUTION.md](EXECUTION.md) for changes, verification and live acceptance limits. [AUDIT.md](AUDIT.md) is the historical pre-refactor inventory; existing remote objects have not been converted.

## Precedence and terminology

This is the current product boundary for file content across all portals, upload transports and storage providers. It supersedes earlier SDD requirements offering browser document previews, extracted-text viewers, inline/media read URLs or an online content editor. Historical plans, reports, acceptance checkboxes and examples are evidence of past work, not authorization to reintroduce those features.

"File contents" means the actual Word/PDF/image/text/media bytes. It does not mean descriptive metadata, filenames, sharing permissions, retention settings or the list of paths inside a ZIP. A remote provider directory is not a file payload. Multipart chunks/staging fragments do not each have to be standalone ZIP files; the completed managed file payload must be a valid ZIP.

## Requirements

- ZIP-01: Every completed Cloud-DMS-managed file payload on remote storage SHALL be a standard ZIP, including single-file uploads, folders/batches, large-file uploads, document submission and any accepted replacement/version upload. No size threshold, alternate portal or direct API route may silently switch to raw original bytes.
- ZIP-02: Physical content metadata SHALL identify the stored ZIP object; logical metadata SHALL preserve original user-facing names, types and sizes. ArchiveMembers SHALL identify paths, parents, directory flags and uncompressed sizes scoped to the package and content version. A logical filename/MIME or provider ID is not proof that the underlying bytes are ZIP.
- ZIP-03: Storage SHALL use non-solid ZIP Store or low-overhead Fastest compression. Large-file implementation limits must fail explicitly or use a ZIP-capable streaming design; they do not permit a raw-storage fallback. This requirement does not assert that a bounded browser ZIP builder can handle multi-GiB files.
- ZIP-04: Authorized users MAY browse the database virtual tree, inspect descriptive metadata, download a package, or download one member. Whole-package downloads retain ZIP semantics; transparent single-file/member downloads return the selected original file. Local extraction is allowed. Selective extraction must retain the existing range/integrity constraints, without downloading/extracting the entire archive onto server disk.
- ZIP-05: The product SHALL NOT render file contents in-browser, including PDF/image/Office previews, extracted document-text tabs, audio/video playback or inline provider viewers. A document-details panel showing title/author/keywords/retention is metadata display, not a file preview.
- ZIP-06: The product SHALL NOT provide an online content editor, save edits directly into a remote document, or integrate an Office/Google Docs/WOPI editor. Users download and edit original files locally. Uploading a replacement is a separate ingestion/version operation and, if retained, must satisfy ZIP-01; it is not an online editor.
- ZIP-07: Preview conversion, preview artifact creation/storage and user-facing inline/stream/text-viewing routes SHALL NOT be part of the supported product. Raw generated PDF/image preview artifacts also violate the ZIP-only storage boundary. Merely disabling the Office converter is insufficient if other preview routes remain enabled.
- ZIP-08: Internal byte-range reads, security scanning, hashing, metadata indexing and existing authorized download transports SHALL remain distinguishable from user-facing preview. Do not remove shared security/storage primitives just because their names contain "read", "text" or "stream". A streaming attachment download is not media playback.
- ZIP-09: Sharing SHALL grant access to the same ZIP-backed logical file/package and its metadata, without creating a raw copy or browser editor. Historical Viewer/Editor role names or CanWrite flags are not evidence that content editing is supported. This refactor does not rename roles, revoke grants or decide to remove metadata-management permissions.
- ZIP-10: Existing raw objects, preview artifacts and null-ArchiveKind rows SHALL be treated as inventory/remediation concerns, not a new product exception. Do not silently reinterpret them as ZIP, delete them, modify migration history or convert remote data during this refactor. A separate approved migration/remediation plan is required before changing existing data.

## SDD reconciliation

The files/user master specifications and archive-transfer specification point here. Preview specifications and their contexts are retained as superseded historical designs. Get-text is unsupported as a user content viewer; read-access is limited to download use at the product boundary. Upload, download, document-submission and sharing specifications inherit this policy even where older examples refer to raw files or Editor roles.

No assertion is made that production settings, physical cloud objects or every route have been verified. The static audit records conflicting code and the next implementation decisions separately.

## Action record and review

- Original request: update SDD and scan both repositories for ZIP/edit/preview mismatches.
- Implementation authorization: the user subsequently requested: "apply your finding to refactor/remove all component that mismatch the requirement about zip only. Even for larege files".
- Shadow plan: close raw ingestion paths; implement bounded large ZIP/ZIP64 packaging and range validation; retire online viewing/conversion; preserve authorized attachment downloads, metadata, quota/scanning and historical cleanup; verify both repositories and reconcile SDD.
- Action/evidence: [EXECUTION.md](EXECUTION.md). No schema migration, data conversion, remote deletion, commit or deployment is part of this work.
- AI Agent Recommendation: perform the documented live-provider/browser acceptance checks before deployment; separately plan historical raw-object remediation if required.
- Human Final Review: implementation was authorized by the instruction above; final acceptance of the resulting code and live environment has not been supplied. No reviewer identity or runtime certification is inferred.
