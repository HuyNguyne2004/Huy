# Tenant and department information editing

Date: 2026-12-05 (Asia/Saigon). Status: implemented locally under the user's explicit acceptance of the proposed CRUD plan. See [own-profile editing](../update-user-profile/SPEC.md) for the account portion.

## Business rules

TenantAdmin can edit only their own Tenant's Name and Description. DepartmentAdmin can edit only their own Department's Name and Description. Employees cannot edit organizations, and TenantAdmin does not gain a department-editing capability through this feature. Existing management/lifecycle APIs are separate.

Name is required, trimmed and limited to 200 characters. Description is optional, trimmed, limited to 500 characters and cleared to null when blank. Department's existing SQL text column needs no schema change for this API limit. IDs, tenant membership, Code, quotas/usage, status, storage configuration, download policies, feature flags, legacy retention fields and server timestamps are not editable here.

Codes remain stable because they participate in organizational storage-folder naming. A display-name/description update does not rename/reparent Google folders, scan storage, alter ZIP objects, change sharing, invalidate sessions or mutate authorization versions.

## API

| Method/path | Role | Input/output |
| --- | --- | --- |
| GET /api/tenant/information | TenantAdmin | OrganizationInformationDto |
| PUT /api/tenant/information | TenantAdmin | Name, Description → updated DTO |
| GET /api/department/information | DepartmentAdmin | OrganizationInformationDto |
| PUT /api/department/information | DepartmentAdmin | Name, Description → updated DTO |

DTO: Id, Code, Name, Description. Code is read-only. PUT replaces the two editable values; a missing/null description clears it. No target tenant/department ID is accepted in either route or body, and the controller fixes the organization kind for each endpoint. Extra JSON keys cannot become entity assignments.

Authorization is enforced by controller role attributes and a live user/role check in the handlers. ActorAsync loads the active signed-in account and verifies persisted role membership and an active tenant. Department resolution requires both the actor's DepartmentId and TenantId to match an active department. No cross-tenant fallback or ID supplied by the browser is used. Rejected roles/membership return 403; a missing/inconsistent organization returns 404. Unauthenticated requests return 401. Validation errors return 400. Existing migration/recovery middleware can temporarily return 409 for writes.

The handler changes only Name, Description and UpdatedAt, then appends UpdateOrganizationInformation with actor/tenant/department/resource IDs in the same database SaveChanges. Audit details contain field descriptions rather than raw profile/contact text. Existing entity concurrency behavior is preserved; no new version column or distributed transaction is introduced. Ordinary concurrent organization edits use the existing last-save-wins behavior.

## Components and UI

- API: OrganizationInformationController with dedicated role-gated read/update actions.
- Application: GetOwnOrganizationInformationQuery/Handler, UpdateOwnOrganizationInformationCommand/Handler/Validator and OrganizationInformationAccess. The common forbidden exception maps to HTTP 403.
- Persistence: existing Tenant/Department columns and AuditLogs. No new dependency, table, schema migration, provider API or worker.
- Frontend: features/profile/OrganizationInformationForm.tsx and profileApi.ts. Admin settings use the same scoped form, with code read-only, name/description inputs, initial-load retry, disabled in-flight submit and truthful success/error states.
- TenantSettingsView now renders the simplified own-profile form without the tenant-information panel. The existing unscanned-download backend policy/API remain; the frontend control was removed on 2026-12-10. The obsolete generic tenant settings write helper and context mutation are removed.
- Department saves refresh DepartmentContext summary; failed overview refresh is distinguished from failed save. The removed TenantAdmin panel no longer invokes organization GET/PUT or its overview-refresh callback.

## Acceptance and deployment

Test self/organization persistence after reload, clearing optional fields, forbidden role access, revoked live roles, mismatched department/tenant membership, input bounds, protection of codes/quotas/identity fields, API failure without false success, and updated shell/overview display. See [implementation and verification](IMPLEMENTATION.md).

No additional migration is required for this CRUD feature. Previously generated migrations (including profile attribute removal and storage consistency work) are separate deployment prerequisites if pending. No user database or cloud storage was modified during this implementation.

## UI removal scope — 2026-12-09

Only the TenantAdmin company-information panel and its caller-specific imports/callback were removed. OrganizationInformationForm is retained for DepartmentAdmin. The backend organization CRUD contracts, database columns, authorization and stored company information are unchanged. TenantSettingsView still loads/saves the same unscanned-large-file download policy; its switch, explanatory copy, API functions and behavior are explicitly retained at the user’s request. No security-scanning change is authorized by this UI task.

## Virus-policy control removal — 2026-12-10

The user released the held UI task and requested removing only the frontend control while retaining backend logic. TenantSettingsView now renders the own-profile form and back navigation without the unscanned-large-file switch, its policy loading/toggle state, related toasts or policy requests. The unused tenant prop, client settings DTO/helpers and endpoint constants were removed. This supersedes the 2026-12-09 instruction to retain that switch. Backend scanning, settings endpoints, AllowUnscannedLargeFileDownload values/defaults and download enforcement remain unchanged; no tenant policy was automatically toggled or migrated. The existing download acknowledgment/security UI remains.

## Compact presentation — 2026-12-10

The retained DepartmentAdmin organization form now shares the compact personal-profile card styles: capped width, 36px single-line inputs, small labels, blue save button and a three-row resizable description. Self-scoped GET/PUT contracts, read-only code, validation and post-save summary refresh remain unchanged. TenantAdmin's company panel remains removed. See [profile/password implementation](../update-user-profile/COMPACT-PROFILE-PASSWORD.md).
