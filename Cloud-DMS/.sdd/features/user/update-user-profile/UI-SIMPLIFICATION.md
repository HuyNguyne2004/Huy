# Profile and audit-list UI simplification — 2026-12-09

## Authorization and scope

User approved execution: remove IP columns and simplify personal profiles for all roles; remove TenantAdmin’s company-information panel; update SDD; keep the virus-related control unchanged.

Executed plan: remove audit-list IP cells and adjust table spans; simplify the shared profile inputs while preserving hidden values; unmount only the TenantAdmin organization form; verify retained download-policy behavior; update the affected specifications and shared context. This approval does not execute the separate DepartmentAdmin report-fix/Gói STARTER plan.

## Implemented behavior

- SystemAdmin, TenantAdmin and DepartmentAdmin activity tables omit IP headers and row cells. Their column counts are 6, 7 and 6 respectively, including loading/empty/error spans. Employee activity cards omit their inline IP text and retain device information.
- Audit collection, persisted IPs, response fields and authorization remain unchanged. Existing SystemAdmin detail-dialog/search and export behavior are retained; this is removal from activity-list presentation, not a purge of IP data.
- OwnProfileForm exposes Họ, Tên, Số điện thoại and Địa chỉ, with email read-only. Location keeps its existing API/database name and 100-character bound. JobTitle and Timezone inputs are removed for all roles using the shared form; loaded values remain in the existing PUT /me request so an unrelated profile edit does not clear them. No new SystemAdmin settings page was added.
- TenantSettingsView no longer renders OrganizationInformationForm for the tenant, nor accepts an organization-refresh callback from TenantPortal. Its explanatory copy now reflects the remaining controls. DepartmentAdmin organization editing and the underlying organization APIs are preserved.
- The unscanned-large-file download-policy switch retains its exact existing state, loading, API calls, handler, displayed label and behavior. Virus scanning and file-download security are unchanged.

## Changed components

Frontend: shared OwnProfileForm; TenantSettingsView/TenantPortal; SystemAdmin AuditLogsView; TenantActivityView; DepartmentLogsView; Employee ProfileView. Updated ProfileForms tests and added AuditTables/TenantSettingsView tests. Existing unrelated frontend changes were retained.

SDD: own-profile, organization-information, three role-specific audit specifications and shared_context. No backend source, schema, migration, configuration, database or remote storage changed.

## Verification action record

Run from Cloud-DMS-FE:

- `npm.cmd run lint` — passed, no TypeScript errors.
- `npm.cmd test -- src/features/profile/ProfileForms.test.tsx src/features/profile/profileApi.test.ts src/features/tenants/views/TenantSettingsView.test.tsx src/layouts/AuditTables.test.tsx src/features/department-admin/DepartmentAdminPortal.test.tsx` — 22 passed, 0 failed.
- `npm.cmd run build -- --outDir "$env:TEMP/profile-audit-ui-build"` — passed; existing large-chunk advisory. Tracked dist output was not changed.
- `git diff --check` — no whitespace errors.

Coverage: populated/empty audit table alignment and IP omission; role-independent profile field removal and label change; preservation of non-null hidden job title/timezone during a visible-field save; existing error/retry/refresh behaviors; company editor absence; preserved virus-policy load and toggle; retained DepartmentAdmin organization screen.

These are local automated checks, not live browser/database acceptance or a full-suite result. No commit, push or deployment was performed. The local implementation and requested SDD synchronization are complete.

## Follow-up — 2026-12-10: frontend virus-policy switch removed

User instruction: remove just the frontend button and keep backend logic. This supersedes the held-switch scope above; earlier test evidence describes the earlier version. Removed TenantSettingsView policy UI/state/effects/requests and dead client-only settings helpers/constants, retaining own-profile editing/back navigation. TenantPortal no longer passes an unused tenant prop. Backend source and tenant policy values were not changed; automatic scanning and existing download rules continue as configured. No newly automatic policy mutation or security bypass was added.

Verification: npm.cmd run lint; npm.cmd test -- src/features/tenants/views/TenantSettingsView.test.tsx src/features/profile/ProfileForms.test.tsx src/features/profile/profileApi.test.ts (13 passed); npm.cmd run build -- --outDir "$env:TEMP/remove-virus-control-build" (passed, existing chunk advisory). Updated test verifies no switch/policy requests while profile/back navigation remains. No database/cloud/configuration/deployment action was performed.
