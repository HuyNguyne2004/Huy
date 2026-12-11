# Project Ownership: team
# Agent Execution: direct

## Governance provenance

- Recorded at: 2026-11-21T19:16:19+07:00.
- Human reviewer: ManhNT, identity supplied by the user; team membership/host identity not independently verified.
- Exact human instruction: `team;direct;ManhNT;approve implementation`.
- Review target: `reviews/resend-invitation-version-sync-2026-11-21.md` and its proposed local implementation/test scope.
- Local implementation and verification are authorized. Production deployment, account repair, live invitation/password submission, Git commit/push, and new dependencies are excluded.
- Runtime identity/enforcement: UNVERIFIED. These records are cooperative workflow evidence, not host-enforced access control.

## Shared contract record — invitation resend correction

- Contract: INV-RESEND-SYNC-1; owner: ManhNT (reviewer supplied by user).
- Producer: DMS invitation resend handler and existing authorization coordinator/outbox.
- Consumers: Auth identity provisioning, Redis authorization projections, invitation activation.
- Compatibility: preserve endpoint, request/result DTOs, scope ownership, roles, token confidentiality, 120-second throttle, and fail-closed version checks. No schema changes.
- Implementation boundary and exact commands: `architecture-profile.md` and `features/user-lifecycle/invitation-lifecycle/TASKS.md`.
- Other feature ownership and legacy reviews are not retroactively approved by this record.
# Storage folder hierarchy and sharing contract

Latest consistency contract (2026-12-05): [partial-tree storage consistency](features/user/partial-tree-consistency/SPEC.md), with checks before operations only, no post-mutation verification, no periodic scanning, and targeted recovery of recorded operations. Drives contain only the branches needed by their objects/folder homes; identical trees are unnecessary. Legacy metadata needs explicit bootstrap; schema migration alone does not provision cloud objects.

Implementation reference (2026-12-05): [physical-first ordinary file/folder moves](features/user/physical-first-moves/SPEC.md) and [validation/recovery record](features/user/physical-first-moves/IMPLEMENTATION.md). This implementation requires its new migration and coordinated API/worker rollout; local verification does not constitute live cloud acceptance.

User-confirmed business context, recorded 2026-12-05 (Asia/Saigon). This section defines the intended mapping; it does not assert that all existing provider folders or provisioning paths have been audited or repaired. When older feature documents describe a different hierarchy, use this clarification for future changes and explicitly report implementation discrepancies.

```text
Configured Google Drive root
├── Tenant A
│   ├── Tenant Admin folder (one)
│   ├── Department A
│   │   ├── Department Admin personal folder (one)
│   │   ├── Employee A personal folder
│   │   ├── Employee B personal folder
│   │   └── Shared folder / Kho chung (one)
│   └── Department B
│       ├── Department Admin personal folder (one)
│       ├── Employee personal folders
│       └── Shared folder / Kho chung (one)
└── Other tenant folders with the same structure
```

- The application folder hierarchy maps to actual Google Drive folders under the configured storage root. Tenant and department boundaries must be preserved. The diagram specifies structural roles, not literal cloud-folder names or naming conventions.
- A tenant contains its department folders and one Tenant Admin folder. Each department directly contains its Department Admin's personal folder, the shared folder and each employee's personal folder **at the same level**. These are sibling folders: employee roots and Kho chung must not be nested under the Department Admin's personal root, and active personal roots must not be nested under Kho chung. Account role does not introduce an extra organizational layer.
- Employee offboarding moves the handed-over content into an isolated handover container **inside Kho chung**; this is a child below the shared root, not a move into the Department Admin's personal root. Department Admin management authority over that content does not change the shared root's physical parent. Empty source roots may be cleaned up by the existing lifecycle workflow.
- Sharing a file or folder grants the recipient access to the original resource through the application. It does not create a recipient-owned copy, move the source into the recipient's personal folder, or change ownership. A recipient can browse the shared resource and download it; folder sharing preserves its hierarchy and applies to its contents and descendants.
- “View” means browsing folder structure and file metadata in the application. Online file-content preview/editing remains unsupported. Remote file payloads remain ZIP objects; ordinary organizational folders are real folder containers, and ZIP-backed uploaded packages remain file resources.
- This hierarchy does not give Tenant Admin accounts permission to participate in document sharing. Existing TenantAdmin sharing exclusions remain in effect; the existence of their folder does not introduce a new upload or sharing capability.
- Structural moves and sharing are separate operations. A move must follow the user-requested physical-first policy: precheck, move existing remote data, trust the successful provider response, then update logical placement. No post-mutation cloud read or periodic tree scan is authorized. Targeted failure recovery remains enabled. Storage-account migration remains a separate transfer workflow.

Documentation action record: user explicitly requested retaining this hierarchy and sharing behavior in SDD. Updated shared context and linked the sharing specification; no source code, database or Google Drive objects were changed.

Clarification and trace (2026-12-10): the user reiterated the sibling level for DepartmentAdmin personal / shared / Employee personal roots. The original shared-context diagram already matched this intent. ExternalFolderService resolves UserRoot and DepartmentSharedRoot directly below the Department node; AccountFolderProvisioningService uses that resolver for both Employee and DepartmentAdmin. Git history shows these parent relationships predate the physical-first/partial-tree changes (ca52ce1a); e3783f64 added TenantAdminRoot, checks and move/provisioning behavior without nesting department children differently. The handover-sharing UI correction changes grants/actions only. No runtime hierarchy rewrite or live cloud repair is warranted by this clarification. See [trace and validation record](features/user/partial-tree-consistency/IMPLEMENTATION.md#department-root-sibling-clarification--2026-12-10).

## Self-profile and organization display information

Implemented contract (2026-12-05): [own-profile editing](features/user/update-user-profile/SPEC.md) and [tenant/department information editing](features/user/organization-information/SPEC.md). Account editing is self-only. The current UI exposes first/last name, contact phone and location (Địa chỉ); job title/timezone remain stored API fields and are preserved during saves, with their inputs removed on 2026-12-09. The existing organization APIs remain self-scoped: tenant name/description for TenantAdmin and department name/description for DepartmentAdmin. Since 2026-12-09 only the DepartmentAdmin organization editor remains in the UI. Organization codes remain immutable in these forms; display-name edits do not invoke storage operations or change sharing/authorization/quota. See the linked implementation record for test evidence and deployment limits.

## Provider-transfer retirement and quota-policy UI removal — 2026-12-06

The SystemAdmin “Di chuyển dữ liệu” provider-transfer feature is retired, including its API, worker, transport/checkpoint adapters and dedicated models. Ordinary file/folder moves and recorded recovery remain; the shared MySQL fence is now StorageOperationGate. Read [retirement/deployment record](features/system-admin/migrate-storage-provider/RETIREMENT.md) before deployment. The user clarified that the quota-policy section to remove is “Chính sách yêu cầu Quota của Tenant” in SystemAdmin tenant details, rather than DepartmentAdmin. Its UI component/client toggle are removed; existing quota requests, approvals and server-side configuration are preserved.

## Employee shared-store shortcut removal — 2026-12-06

Employee Share vào kho chung (DepartmentSharedLinks) is retired with its creation/unshare APIs, UI, ACL shortcut, cleanup and lifecycle materializer. It no longer provides department-wide access to personal files. Regular user/team/file/folder sharing, View Shared, actual Kho chung resources and standard handover remain. Source files and independent grants are retained; the new removal migration invalidates linked-file authorization versions, queues permission refresh and drops only the shortcut table. See [retirement and validation record](features/user/share-to-department-shared/RETIREMENT.md). No live migration was applied.

## Tenant audit visibility — 2026-12-06

The clarified [TenantAdmin audit contract](features/tenant-admin/get-audit-logs/SPEC.md) allows tenant-wide activity, including employees and other TenantAdmins, while excluding SystemAdmin accounts and foreign-tenant actors. This supersedes the earlier self/DepartmentAdmin-only interpretation. Tenant-scoped background events remain visible; existing search/action/upload filters still apply. The same actor policy protects tenant, department and legacy audit queries when called by TenantAdmin. No audit data was deleted or rewritten.

## Department audit visibility — 2026-12-06

[DepartmentAdmin audit logs](features/department-admin/get-audit-logs/SPEC.md) require both event and actor membership within the caller's tenant/department and exclude SystemAdmin, legacy global Admin and TenantAdmin actors. Department-scoped automated events remain visible; global/tenant-only events and other departments' actors are excluded. The legacy query follows the same rule, and department accounts cannot use the tenant-wide audit query. TenantAdmin/SystemAdmin audit policies remain as previously documented. No audit rows were rewritten or deleted.

## Tenant quota editor consistency — 2026-12-06

[SystemAdmin tenant quota editing](features/system-admin/allocate-tenant-storage-quota/SPEC.md) refreshes Provider availability for each tenant/provider context and awaits post-save quota, Provider summaries and filtered tenant-list refresh. Limits use raw bytes, with no UI capacity fallback. Explicit 0 remains visible, but since 2026-12-10 it can only save when no protected usage/department commitments remain; blank/invalid input cannot save, and absent/null/negative API quotaBytes returns 400. Saved-but-incomplete refresh is reported separately and blocks further increases until reload. Existing lock monitoring remains; the reduction service now independently checks child grants and department budgets instead of relying only on cached allocation counters.

## Profile and activity presentation — 2026-12-09

[Personal profiles](features/user/update-user-profile/SPEC.md) display name, phone and Địa chỉ (stored as Location); job title/timezone inputs are hidden for all roles and their values are preserved on save. TenantAdmin company-information panel is removed; DepartmentAdmin organization editing remains. Activity tables omit IP columns, and employee activity cards omit inline IP text. Backend audit collection and organization/profile schemas remain unchanged. The TenantAdmin virus-related download-policy control remains intact. See [implementation and validation](features/user/update-user-profile/UI-SIMPLIFICATION.md).

## Department storage reporting — 2026-12-09

The [DepartmentAdmin storage report](features/department-admin/storage-report/SPEC.md) now uses a dedicated endpoint. Totals cover all active department-owned private/shared files, with quota usage from department counters and active-file bytes displayed separately. Detailed rows remain restricted to Kho chung and the caller’s own files; department-wide totals do not grant private document access. Filtering/sorting precede server pagination; overview totals remain unchanged between pages. Providers are real allocated/used providers, with no fabricated capacity/name. TenantAdmin quota UI no longer displays the “Gói STARTER” plan badge. Existing quota locks and virus-related controls remain unchanged.

## Frontend virus-policy control removal — 2026-12-10

The user released the previously held task and removed the TenantAdmin unscanned-large-file policy switch from the frontend. Dead UI policy requests/helpers were removed. Backend automatic scanning, policy endpoints, stored policy values/defaults and download enforcement remain unchanged; removing the switch does not automatically rewrite tenant settings. This supersedes earlier notes that the switch is retained. See [implementation record](features/user/update-user-profile/UI-SIMPLIFICATION.md).

## Request-specific tenant filtering and SystemAdmin audit classification — 2026-12-10

AppDbContext always installs a stable tenant-filter model and parameterizes the current context’s tenant/bypass state. Never conditionally install filters or embed the first request’s tenant as a constant in OnModelCreating. Retain existing non-tenant filters, nullable-tenant behavior and background/bootstrap scope; audit handlers still enforce their explicit role boundaries. SystemAdmin audit allows the exact User/UpdateOwnProfile account event without mistaking Profile for a file action, and excludes file-resource entities even for generic Rename/Copy events. TenantAdmin and DepartmentAdmin actor/event restrictions remain. See [correction contract and tests](features/system-admin/get-audit-logs/TENANT-SCOPE-CORRECTION.md).

## Compact profiles and real password changes — 2026-12-10

TenantAdmin, DepartmentAdmin and Employee share compact profile cards with 36px inputs and responsive field columns. A separate password card calls the existing POST /api/me/password using current/new password only, validates confirmation and the Auth service's 12–72 UTF-8 byte rule, and signs out after success. Existing backend hash verification, attempt limits, session invalidation and outbox recovery remain authoritative. No new backend/schema change, security tab, company panel or virus-policy control. See [current contract](features/user/update-user-profile/SPEC.md) and [implementation/validation](features/user/update-user-profile/COMPACT-PROFILE-PASSWORD.md).

## Folder upload batching — 2026-12-10

The shared upload hook now routes the complete new folder selection once, producing one bounded ZIP/package request with original paths and explicit directories. Do not resolve folder-member basenames against top-level files or invoke the upload router per member. Flat replacements remain separate; existing oversized tree/large ZIP routing and backend package-name auto-renaming remain. No backend/schema change. See [correction contract and tests](features/files/archive-transfers/FOLDER-BATCHING.md). The reported production empty 500 still needs its API exception log; fixing batching alone is not evidence that the server failure is resolved.

## DepartmentAdmin sharing of handover folders — 2026-12-10

Employee offboarding now has durable actor/tenant-scoped receipts, ordered user-row locking and explicit frontend replay keys. Matching retries reuse the original handover/result and resume required security submissions; they never bypass current caller permissions or reactivate/re-offboard a later lifecycle state. SecurityEnqueuedAt records accepted coordinator submissions, not completed Redis/Auth publication; fail-closed projection rules remain. NotificationQueue stages in-app and email intents; EmailDeliveryWorker owns SMTP with DB leases/retries, and activation tokens are obtained from Auth only at delivery. No file scanning/verification loop is added. Requires migration 20261210123653_AddOffboardingReceiptsAndEmailDelivery. See [current implementation, deployment and verification limits](features/user-lifecycle/offboard-employee/RETRY-AND-DELIVERY.md).

Individual-file follow-up: FileSharingPolicy.CanManageFileAsync is now shared by all four file-sharing handlers (recipient list/candidates/share-update/revoke). DepartmentShared files require the active same-tenant manager, live DepartmentAdmin role and active matching department drive; populated file DepartmentId must agree. This includes handover roots and nested subfolders. Historical OwnerId alone does not grant shared-drive management. Personal ownership, TenantAdmin exclusion, recipient restrictions, Viewer read-only behavior, handover flags and existing grant/version/outbox persistence remain. Direct file sharing does not expose siblings or parent folders. See [implementation and 99-test verification](features/user-lifecycle/offboard-employee/FOLDER-SHARING-INTEGRATION.md#individual-file-sharing-in-handover-folders--2026-12-10).

Backend follow-up: FolderSharing.RequireOwnerAsync previously blocked every DepartmentShared folder with a Personal-only predicate, causing GET shares/candidates and share/revoke to reject the valid manager. Its entry check now verifies active same-tenant user, live DepartmentAdmin role, active department and matching department drive (plus consistent populated folder DepartmentId). Viewer recipients, other departments/tenants and TenantAdmin/mixed-role actors cannot manage these shares. Existing mutation ACL/session/lock checks remain; OwnerId and IsPendingHandover are preserved. See [backend correction and test scope](features/user-lifecycle/offboard-employee/FOLDER-SHARING-INTEGRATION.md#departmentadmin-handover-sharing-backend-correction--2026-12-10).

Kho chung now connects the same-department manager's folder/file sharing actions to ShareModal, including isolated handover containers and their descendants. The UI no longer excludes DepartmentShared simply because of drive kind or the handover flag. Read-only views do not expose sharing, and the existing backend role/ACL/lock checks remain authoritative. Keep IsPendingHandover true; no shared-handover confirmation/unlock or department-wide visibility is introduced. Employee recipients remain Viewer-only and TenantAdmin sharing remains excluded. See [implementation and regression tests](features/user-lifecycle/offboard-employee/FOLDER-SHARING-INTEGRATION.md#departmentadmin-kho-chung-sharing-ui-correction--2026-12-10).

## Vietnamese account name labels — 2026-12-10

Explicit product convention: firstName is **Họ**, lastName is **Tên đệm và tên**. Frontend profile, account creation/editing, invitation/replacement and offboarding forms use this mapping, including their state bindings and examples. FullName continues to concatenate firstName then lastName. Do not rename API keys or automatically swap historical stored values. See [name-field contract and verification](features/user/update-user-profile/SPEC.md#vietnamese-name-field-presentation--2026-12-10).

## Department quota commitment protection — 2026-12-10

TenantAdmin reductions cannot reclaim department quota already assigned to members or Kho chung. Total and per-provider write paths recheck actual child allocations, cached counters, usage and legacy UserStorageQuota/SharedQuota budgets inside their existing transaction. Provider GET returns guarded row bounds and additive minimumTotalQuotaBytes; both editors prevent reductions below those limits. Existing provider-specific conservative usage subtraction, role scopes, lock monitors and SystemAdmin tenant protection remain. No historical quota repair or migration is automatic. See [implementation and validation](features/tenant-admin/allocate-department-storage-quota/REDUCTION-PROTECTION.md).

## Uploaded-folder explorer — 2026-12-11

Uploaded folder/batch packages open inline through DriveView, replacing ArchiveBrowser's modal tree. ArchiveExplorerBoundary retains the ordinary explorer's folder/filter/layout state. Virtual paths/member IDs never enter normal CRUD/document APIs; virtualContents keeps individual-member mutation controls disabled and excludes document menus/modal containers. Employee and DepartmentAdmin private/Kho chung/received entry points share this behavior. See [original UI implementation and verification](features/files/archive-transfers/INLINE-EXPLORER.md).

## Add files to uploaded folders — 2026-12-11

Verified single-ZIP folder/batch packages support additions at the current virtual path through explicit backend-granted upload capability. Owners and existing same-department shared-drive managers must retain live file-update/upload/read permissions; sharing recipients remain Viewer-only. A durable ArchiveUpdateOperation stages additions, rebuilds/validates/scans a new ZIP, and atomically publishes the existing FileEntry's next content version, full manifest, compressed quota delta, audit and search outbox. Existing package ID, shares, owner, path, retention and old-version availability are retained. SQL locks, expected version/location checks and fenced leases prevent stale publication/acknowledgements. Known-operation cleanup/recovery is retained; no periodic healthy-drive scans or post-mutation physical verification is introduced. Single-ZIP large updates use Upload limits and bounded-memory/disk ZIP assembly; scan coverage is not bypassed. Composite multi-chunk packages remain read-only for additions to prevent misaccounting across allocations/providers. Requires the additive AddArchiveUpdateOperations migration and backend/frontend deployment. See [API, implementation and validation](features/files/archive-transfers/ADD-FILES.md).
