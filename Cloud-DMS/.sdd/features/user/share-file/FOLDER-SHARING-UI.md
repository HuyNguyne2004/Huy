# Ordinary-folder sharing in Employee and Department Admin

## Sharing-dialog permission update (2026-11-30)

User authorized removing the misleading Chỉnh sửa option. ShareModal now displays Xem / Tải xuống and submits Viewer for every new file/folder share. Both the new-recipient role selector and existing-recipient Viewer/Editor selector are removed. Existing elevated grants are shown accurately as Quyền cũ with their role; owners may explicitly downgrade them to Viewer while retaining their expiration, or revoke them. Opening the dialog does not automatically change existing grants. Backend role contracts and historical Editor grants remain compatible; this is a sharing-dialog change, not a database migration or a global removal of ResourceRole.Editor. Earlier Viewer/Editor UI descriptions below are historical and superseded by this update.

Action record: ShareModal and its existing tests updated. Focused sharing/outgoing UI tests: 19 passed; frontend production build and git diff --check passed. No database, remote-storage, commit or deployment changes.

Date: 2026-11-29 (Asia/Saigon). Authorization: user explicitly requested adding the folder-sharing option in both portals. Status: implemented locally; final human acceptance/live deployment not supplied.

## Contract and shadow plan

Expose ordinary personal-folder sharing through each folder's three-dot menu, reuse the email suggestion/token picker and recipient management, and connect email-oriented APIs to existing folder ResourceGrants/coordinator authorization. Preserve ZIP package/file resource identity, TenantAdmin exclusion, tenant isolation, expiry, handover locking and inherited access. No new cloud copy, online preview/editor or per-member sharing is introduced.

Employee: DriveView shows Chia sẻ thư mục for ordinary personal folders when a callback exists and the view is writable; pending handover folders keep their existing action restrictions. UserPortal opens the shared dialog with resource type folder. Department Admin: the private-folder menu opens the same dialog; system-root placeholders and pending handovers do not receive this action. The dialog states that permissions cover nested folders/files, including future children. Direct recipients can be listed, updated and revoked. Ancestor/inherited recipients are not presented as direct grants.

ZIP-backed uploaded folder/batch packages remain FileEntry resources (UI type file, archiveKind folder/batch) and continue using file sharing. Never choose the API from a folder icon, MIME or archiveKind alone.

## Backend

FoldersController adds authenticated, no-store recipient/candidate reads and owner-authorized share/revoke operations:

- GET /api/folders/{id}/shares
- GET /api/folders/{id}/share-candidates?q=...
- POST /api/folders/{id}/share with email, Viewer/Editor role and optional expiresAt
- DELETE /api/folders/{id}/share/{recipientId}

Mutations accept Idempotency-Key and delegate to the existing ManageAccessCommand with UpsertFolderGrant/RevokeFolderGrant. This retains coordinator receipts, authorization/version rechecks, inherited ACL behavior, audit/outbox publication and handover guards. Ordinary-folder email APIs require a non-deleted personal folder whose DriveOwnerId is the actor in the authenticated tenant. Non-owners/cross-tenant callers cannot enumerate recipients. Recipients must belong to the same tenant; new grants reject self, inactive accounts and TenantAdmin (including mixed-role accounts). Viewer/Editor are the existing permission roles, not online content editors. No migration or storage API changes are needed.

File recipient/candidate queries gain an explicit optional folder mode, defaulting to prior file behavior. Folder reads use ResourceGrants scoped by tenant, resource kind, principal kind, folder ID and unexpired grant. Email suggestions exclude existing active direct recipients and retain the existing 10-result bound, prefix preference and rate limiter.

## Action record and validation

Changed backend: FoldersController, FolderSharing command/guard and folder-aware GetFileShares/GetShareCandidates queries. Changed frontend: DriveView, UserPortal, DepartmentFilesView, ShareModal, ShareRecipientPicker and driveApi folder-sharing helpers. Added backend owner/recipient isolation tests and frontend tests that click both actual folder menus and exercise folder lookup/share/revoke for both roles.

- CleanArchCqrs.Tests: 1076 passed, 7 existing skips, 0 failures.
- CloudDms.UnitTests: 131 passed, 0 failures.
- Frontend Vitest: 146 passed across 23 files.
- API build and frontend production build passed; frontend output is outside the repository under the temporary directory. Existing bundle-size warning remains.
- Frontend npm run lint (tsc) reports 5 pre-existing errors: AuthUser.tenantName in TenantContext (3), duplicate StorageGrowthPoint export, and Standard not assignable to TenantPlan. A read-only TypeScript compiler overlay using HEAD versions of changed files reproduces the same five baseline diagnostics; there are no new diagnostics from this feature.
- git diff --check passes in both repositories. No live browser/cloud acceptance, user database mutation, migration, commit or deployment was performed.

Review/use: restart the updated API and frontend; open a personal folder's three-dot menu and choose Chia sẻ thư mục. Share with an eligible colleague, verify the folder in Được chia sẻ and nested/new-child access, change permission, revoke and confirm access denial. Complete live acceptance in the normal configured environment before deployment.

## Shared-folder hierarchy correction (2026-11-29)

Authorization: user requested execution of the fix after investigation of folders appearing flattened for recipients. Scope: shared-list queries/controller, shared-folder navigation/view, regression tests and this contract. No migration, cloud operations or change to grants is required.

The folder hierarchy was intact in SQL. The shared-file query included every file inherited through a folder grant, and the frontend rendered that global file list alongside the folder browser, including while browsing a folder. This made inherited files appear as separate root shares.

Root browsing SHALL show shared folder roots and independently shared files. Files accessible only through a folder grant SHALL appear inside that folder. Opening a folder SHALL show only its immediate subfolders and files; breadcrumbs restore parent/root navigation. An independently granted file remains available at the root even if it also belongs to a shared folder. Existing inherited permissions, future-child access, revocation, tenant isolation, TenantAdmin exclusion and ZIP package identity remain enforced by the existing authorization logic.

Implementation: GetSharedFilesQuery gains DirectOnly (default false for existing internal/global queries). GET /api/files/shared defaults directOnly to true. GetSharedChildren uses DirectOnly at the root and FolderId with inherited access inside a folder. The frontend explicitly requests directOnly=false for nonempty global file searches, allowing intentional descendant search results. SharedFolderBrowser notifies SharedFilesView when navigation changes; the independent/global file list and its pagination are hidden while inside a folder. Changing search or shared tab resets navigation to the root.

Action record: modified GetSharedFilesQuery, GetSharedChildrenQuery, FilesController, driveApi, SharedFolderBrowser and SharedFilesView. Added root/direct-share regression coverage, multi-file/nested-folder assertions and frontend navigation coverage. Verification: CleanArchCqrs.Tests 1077 passed, 7 existing skips; frontend Vitest 152 passed across 24 files; API Release build and frontend production build passed. Frontend typecheck retains the same five baseline errors documented above. No live database/cloud/browser acceptance or deployment was performed. Restart both API and frontend to test the updated contract together.

## Outgoing shares: Tôi đã chia sẻ (2026-11-29)

Authorization: user explicitly requested execution after investigation showed the outgoing tab only queried legacy FileShares. Scope: outgoing listing/recipient DTOs and query, file-recipient query, frontend outgoing mapping/view/actions, regression tests and this documentation. No database schema or cloud object changes.

GET /api/files/shared-by-me now discovers active direct grants for owned files and personal folders from ResourceGrants, with FileShares retained for legacy file shares. Ordinary folders are returned as one resource, without flattening their inherited contents. Eligible user principals belong to the authenticated tenant, are active, are not the actor, and do not hold TenantAdmin. Team principals must exist in the same tenant. File scope requires current ownership, tenant match, non-deleted Active lifecycle; ordinary folder scope uses personal DriveOwnerId ownership and excludes deleted folders. Expired grants/shares do not contribute.

The existing response gains additive resourceType (file/folder) on items and principalKind (User/Team) on recipients. Legacy and modern entries are deduplicated by resource and principal kind/ID; a modern grant supplies the displayed permission when both exist. ZIP folder/batch packages remain resourceType=file. Search, recipient-email filters, sorting, total counts and pagination cover the combined resource list. Only lightweight resource keys are merged before database pagination; details and recipients are hydrated for the selected page. Folder size is not an aggregate and is displayed as an em dash. Existing date sorting remains based on resource creation time.

SharedByMeView preserves the explicit resource type when opening ShareModal. Clicking an ordinary folder opens sharing management; file download/metadata actions are disabled for ordinary folders. User revocation selects the folder or file share endpoint; team revocation uses the existing file-access mutations endpoint with the correct resource/principal kind and an idempotency key. Bulk revocation reports successful/total recipients and does not claim full success after partial failures. The file-recipient GET query also merges modern user grants so grant-only files have recipients in the management dialog. Teams are displayed/revoked in the outgoing list; the email dialog continues to manage user recipients.

Action record: changed GetSharedByMeFilesQuery, SharedByMeFileItemDto/SharedByMeRecipientDto, GetFileSharesQuery, driveApi, drive.types and SharedByMeView. Added SharedByMeTests and SharedByMeView.test.tsx. Verification: backend suite 1079 passed, 7 existing skips; frontend 158 tests passed across 25 files; API Release build and frontend production build passed. Frontend typecheck reports only the same five baseline errors documented above. Coverage includes ordinary-folder visibility, grant-only/legacy file compatibility, duplicate recipients, ZIP identity, pagination/search/type/email filters, expiry/revocation, deleted resources, inactive/TenantAdmin recipients, tenant/ownership boundaries, teams, and management routing in Employee/DepartmentAdmin. No live MySQL/cloud/browser acceptance, migration, deployment or commit was performed. Restart the updated API and frontend together.

## Receiver folder listing: production snapshot compatibility (2026-11-30)

Authorization: user explicitly requested execution after investigation of DepartmentAdmin sharing successfully while the receiving Employee could not see the folder. Scope: GetSharedChildrenQuery, SharedFolderBrowsingTests and this contract. No changes to grants, migrations, storage providers, frontend or Redis schema.

Root cause: folder listing called IAccessSnapshotStore.ReadAsync with AuthorizationTarget("folder", id). RedisAccessSnapshotStore supports file/user/department/tenant/none, so its production validator rejected that request with ArgumentException before folder metadata could be returned. Share mutations use a supported context-only snapshot and SQL folder ACL, so sharing could succeed while browsing failed. Previous browsing tests used a snapshot mock that accepted every target kind and missed the incompatibility.

Contract: folder browsing SHALL read the supported AuthorizationTarget("none", null) security context, resolve the current folder resource and inherited grants through IFileAclQuery, and use AuthorizationTarget("folder", id) only when evaluating the resulting SQL-backed ACL. Do not add folder to the Redis target allowlist without implementing a complete snapshot contract. User/tenant/session identity, readiness, scope completeness, file.read permission and current folder ACL must still be enforced. Recheck ACL fingerprints and authorization stamps after loading nested results; generation/session/user/scope/resource-version changes reject the response.

Regression: SharedFolderBrowsingTests now exercises the real RedisAccessSnapshotStore target validator and JSON parser with a stub Redis transport/readiness implementation. The scenario uses DepartmentAdmin and Employee users in the same department, an ordinary personal folder, a nested folder and a file. Root listing returns the folder without flattening its files; opening the folder returns its immediate child folder/file. Requests to the Redis transport use only the supported context-only target. Missing permission, blocked session, unavailable security, generation changes and revoked grants remain denied; existing tests retain user/team inheritance, expiry and in-flight revocation coverage.

Action record: backend-only correction; focused browsing tests: 3 passed. API Release build passed with zero warnings/errors; git diff --check passed. Full CleanArchCqrs.Tests run: 1128 passed, 7 skipped, 1 unrelated multipart-upload failure (DirectCloudUploadTests.CompleteAsync_WhenNeitherPartsNorExternalCloudFileIdProvided_ThrowsArgumentException expects ArgumentException but receives NotSupportedException from MultipartUploadService.StorageAsync). The failing path does not invoke the changed folder-listing handler; upload code/tests were not modified. No live MySQL/Redis/cloud/browser acceptance, user-data mutation, commit or deployment was performed. Restart the API after building; existing valid folder grants do not need to be recreated. Employee acceptance: reload Được chia sẻ với tôi, open the shared folder and verify nested access, then revoke it as the owner and confirm access is removed.
