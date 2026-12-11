# Uploaded folders use the normal explorer — 2026-12-11

## Authorized change and cause

The user approved making uploaded folders use the same explorer UI as created folders, retaining ZIP storage and existing permissions, and updating the SDD. Previously ordinary Folder/FileEntry navigation used the main explorer, while folder/batch ZIP FileEntries opened ArchiveBrowser as a modal containing an expandable tree. This was a frontend rendering split; the uploaded hierarchy was still indexed as ArchiveMembers.

## Current browsing behavior

- Uploaded folder/batch packages now open inline in the content area through **the same DriveView renderer** used for normal drive browsing. The ArchiveBrowser export is retained for compatibility, but it is an inline adapter/section, not a dialog or overlay. Grid/list layouts, folder cards, file icons/rows, search and sort controls share the real component rather than copied styling.
- ArchiveExplorerBoundary keeps the ordinary explorer mounted and hidden while browsing the package. Returning restores its folder, filter/search, page and layout state. Parent breadcrumbs route to the original real-folder navigation callback; internal breadcrumbs route only to package paths.
- Each directory displays its immediate children. Internal navigation preserves the selected layout, and refreshing preserves a valid current directory/search/layout. If the refreshed manifest no longer contains that directory, return to the package root. Native browser Back exits the package so the host's existing normal-folder history handler is visible; archive steps themselves use breadcrumbs rather than inserting fake normal-folder history entries.
- Suppress a duplicate selected-root directory only for archiveKind=folder, a single manifest root directory, and a proven name match (exact package name or its storage .zip suffix removed). Do not flatten arbitrary sole subfolders, multiple batch roots, or renamed packages whose original root name differs. A real folder name ending in .zip remains valid.
- File/directory names and original uncompressed sizes come from the manifest. Members have no independent document dates/keywords; absent dates show a dash and the grid omits the nonexistent keyword section. Owner display inherits the package owner. Do not fabricate document metadata from manifest indexing timestamps.
- Name search is local to the current internal directory; it is not the normal drive's content/semantic search. Sorting and view controls remain available. Empty directories, loading, refresh/retry and failed download states have explicit UI. Old package responses are ignored after switching packages; stale member rows are not shown during loading or after a failed/revoked manifest refresh.
- A file inside the package, even one named .zip, downloads as a member; it does not open another package explorer or an online preview. Whole-package download remains a separate action using the original package identity.

## Identity, permissions and storage

Archive navigation is separate from database folder IDs: folder paths are adapter-local and file rows use namespaced virtual IDs. Those IDs are mapped back to the real package ID/member ID solely for downloadArchiveMember. They must never reach normal folder/file CRUD, document details, retention, replacement, history or sharing APIs.

DriveView's explicit virtualContents capability forces individual-member read-only behavior even if a caller omits isReadOnly. It removes document context menus and document-modal containers entirely for members, not merely their share callback. Rename, move, delete, star, metadata edit and individual sharing remain unavailable. A subsequent authorized addition feature supplies an explicit virtualUploadActions slot and onUploadFile capability only after the backend grants upload context; this permits file/folder selection and drag-and-drop without enabling ordinary member CRUD. Whole-package sharing still uses the root resource outside this view. See [versioned additions](ADD-FILES.md); do not remove the virtualContents safety boundary to enable uploads.

The existing GET /api/files/{id}/archive manifest and member/whole-package download flows remain authoritative. Their tenant/session/ACL, package/content version, scan and unscanned-download policy checks still apply to each request. Receiver Viewer rights, TenantAdmin sharing exclusions, handover isolation and original OwnerId are unchanged. Browsing uses database metadata; it does not download/extract the ZIP or enumerate Google Drive.

The original inline-explorer change did not alter ZIP storage, compression, upload routing, quota accounting or provider mappings. Bounded initial folder uploads remain one ZIP with virtual members; existing oversized folder-tree/large-file fallback keeps its representation and ordinary-folder navigation. The later [addition feature](ADD-FILES.md) has its own backend API, configured update limits and additive database migration; the original UI-only deployment statement does not apply to that feature.

## Integration points / action record

All paths below are in the separate Cloud-DMS-FE repository:

- src/features/drive/components/ArchiveBrowser.tsx: inline package adapter, hierarchy/root handling, loading/error/refresh, guarded member download and mounted-parent boundary.
- src/features/drive/views/DriveView.tsx: virtualContents capability, custom navigation header/context root label, guarded menus/modal container, accurate missing metadata, keyboard folder navigation and shared presentation.
- src/features/drive/components/FolderBreadcrumb.tsx: optional context root label; normal real-folder callback contract remains.
- src/features/user/UserPortal.tsx: private/received package entry points; clears the package when account/tab context changes.
- src/features/department-admin/views/DepartmentFilesView.tsx: DepartmentAdmin private explorer.
- src/features/department-admin/views/SharedStoreView.tsx: DepartmentAdmin Kho chung.
- src/features/department-admin/views/DepartmentSharedFilesView.tsx: received files/folders; the underlying shared-folder browser remains mounted for return navigation.
- src/features/user/views/EmployeeSharedStoreView.tsx: Employee Kho chung now opens packages through the same path instead of the old no-op open callback. Existing read-only scope remains.

Existing normal folder CRUD/sharing callbacks and upload hooks were retained. Prior uncommitted offboarding work in both repositories was preserved; its database migration is separate from this frontend-only change.

## Validation and limits

- **121 tests passed across 17 frontend test files.** Coverage includes the real shared DriveView renderer, root/nested/empty directories, same basenames in separate paths, batch roots, root-name normalization, keyboard folder navigation, grid/list preservation, local search, refresh/versioned member-ID replacement, stale responses, access/download errors, nested ZIP member downloads, parent restoration/native Back exit, received files, Employee Kho chung, existing folder-sharing/handover menus, normal search/navigation/trash and existing upload routing.
- TypeScript (`npm.cmd run lint`) and production build pass. Build output was directed to a temporary directory, preserving existing tracked dist files.
- Local headless Edge/Playwright visual check at 1365px and 390px inspected desktop grid/list and mobile layouts with a mocked manifest. No JS page errors, accidental document API requests, modal dialogs or horizontal page overflow were observed. Missing folder-date rendering found in the visual check was corrected. Temporary harness files/server were removed/stopped afterward.
- No live account, cloud object or database was changed. Component/mock-browser tests do not prove deployed Auth/Redis/MySQL/provider behavior. Existing backend archive authorization and extraction implementations were reused, not bypassed or reimplemented. No commit, push or deployment was performed.

Focused regression command, from Cloud-DMS-FE:

```powershell
npm.cmd test -- src/features/drive src/features/department-admin/views/DepartmentFilesView.test.tsx src/features/department-admin/views/DepartmentSharedFilesView.test.tsx src/features/department-admin/views/SharedStoreView.sharing.test.tsx src/features/user/views/EmployeeSharedStoreView.archive.test.tsx src/features/file-upload/fileUpload.test.tsx
npm.cmd run lint
```

Deploy the frontend to expose this behavior. Keep the existing backend archive manifest/download capabilities; do not decompress or migrate remote packages to make the UI look like normal folders. This document supersedes older archive-modal/expand-collapse UI descriptions, not the archive storage/access contracts.
