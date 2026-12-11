# TenantAdmin audit visibility

Date: 2026-12-06 (Asia/Saigon). Implemented locally under the user's clarified instruction: **TenantAdmin may view all activity within its tenant, excluding SystemAdmin activity and actors belonging to another tenant.** The earlier self/DepartmentAdmin-only interpretation is superseded.

## Visibility contract

- AuditLog.TenantId must equal the authenticated TenantAdmin's tenant. Existing route/query tenant pinning and foreign-department rejection remain.
- For user-attributed events, AuditLog.UserId must identify a user belonging to that same tenant. Exclude actors holding SystemAdmin or the legacy global Admin role, even when a local role is also assigned.
- Include the tenant's employees, DepartmentAdmins, other TenantAdmins and other tenant-local users. Activity history is not hidden merely because an account is inactive.
- Preserve tenant-scoped background events with no user actor. Global events (null tenant) and events scoped to other tenants remain excluded. A non-null unresolved/foreign actor ID does not qualify as a local user.
- Existing action, search, department and optional upload-exclusion filters still apply. This change widens neither the requested tenant nor existing action-filter choices.
- Apply actor visibility before count, ordering and pagination, so hidden actors cannot affect visible rows, totals or search results.

AuditLog.UserId is treated as the recorded actor, not EntityId/the affected account. The current schema has no role-at-event snapshot: classification uses present Users/UserRoles. Historical roles or missing/incorrect actor attribution cannot be reconstructed by this query correction. No historic audit row is rewritten or deleted.

## Implementation

TenantAuditVisibility.ForTenantAdmin is a shared IQueryable policy, using explicitly tenant-scoped user IDs and excluding elevated global roles. It is applied only for a TenantAdmin caller in:

1. GetTenantAuditLogsQueryHandler (GET /api/tenants/{tenantId}/activity).
2. GetDepartmentAuditLogsQueryHandler when TenantAdmin requests a department audit.
3. The legacy GetAuditLogsQueryHandler, preventing a less restrictive alternative query.

SystemAdmin audit/support queries retain their existing authorization and visibility. DepartmentAdmin's own audit scope is unchanged. TenantActivityController documentation and frontend description/search/actor labels were corrected to avoid promising unfiltered system-wide history. No DTO, endpoint shape, schema, migration or dependency change is needed.

## Verification record

- 17 audit tests passed with the AuditLogs/TenantAuditVisibility filter. Tests cover local employee/other-TenantAdmin inclusion, SystemAdmin and mixed global/local role exclusion, foreign actors targeting the current tenant, foreign/global audit rows, tenant background events, inactive local actors, pagination/counts/search, legacy and department-query bypass protection, SystemAdmin support behavior, and existing tenant/department IDOR/upload-filter regressions.
- API Release build passed, 0 errors; existing compiler warnings remain.
- Frontend TypeScript checking passed for the updated view copy. No frontend behavior or API shape changed.
- Backend/frontend diff whitespace checks passed (Git line-ending notices only).

Commands: dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~AuditLogs|FullyQualifiedName~TenantAuditVisibility' --logger 'console;verbosity=normal'; dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --no-restore -c Release; npm.cmd run lint. Logs are in the local temporary directory with the tenant-audit-visibility- prefix.

No live database/browser acceptance, database mutation/migration, secret/configuration change, commit/push or deployment was performed. Other in-progress workspace changes were retained. Validate in the configured environment with TenantAdmin accounts from two tenants and a SystemAdmin account; confirm both list items and total counts follow the contract while employee activity remains available under the chosen action filters.

Department boundary clarification (2026-12-06): the tenant-wide query is reserved for TenantAdmin/SystemAdmin callers. Department accounts must use the department-scoped query and its actor restrictions; see [DepartmentAdmin audit contract](../../department-admin/get-audit-logs/SPEC.md). This closes an alternate-query bypass without changing the TenantAdmin visibility policy above.

## Activity-list presentation — 2026-12-09

The activity table no longer displays an IP column. Header/data cells were removed and loading/empty/error colspan values adjusted. Backend IP capture, DTOs, stored audit records, filtering, authorization and existing export/detail contracts remain unchanged. Employee activity cards likewise omit their inline IP text. This is presentation-only; it does not implement IP deletion or redaction from every API/detail view. See [UI implementation record](../../user/update-user-profile/UI-SIMPLIFICATION.md).

## EF tenant-model cache correction — 2026-12-10

AppDbContext tenant filters now evaluate the current context’s role/tenant through query parameters, independent of the role that first built the cached EF model. This prevents both inherited foreign-tenant restrictions and missing tenant filters after SystemAdmin/bootstrap initialization. This audit feature’s existing explicit actor/event visibility boundaries remain unchanged. See [correction record](../../system-admin/get-audit-logs/TENANT-SCOPE-CORRECTION.md).
