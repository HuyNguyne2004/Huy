# DepartmentAdmin audit visibility

Date: 2026-12-06 (Asia/Saigon). Implemented locally under the user's instruction to show only department-local activity and exclude SystemAdmin, TenantAdmin and users from other departments.

## Contract

For a DepartmentAdmin caller, both AuditLog.TenantId and AuditLog.DepartmentId must match the caller's pinned tenant/department. A user-attributed row is visible only when its recorded actor belongs to that same tenant and department and holds none of SystemAdmin, legacy global Admin, or TenantAdmin roles. Mixed local/higher-role accounts are excluded. Self, other local DepartmentAdmins and local employees remain eligible; inactive accounts' local history is not automatically discarded.

Department-scoped automated events with no UserId remain visible, consistent with the tenant audit policy. Tenant-only, global, foreign-department and foreign-tenant events are not included. A local actor does not make an event scoped to another department visible; an event targeting the local department does not make an outside actor eligible.

Search, action filters, count and pagination operate on the restricted query. Existing department IDOR checks and membership fallback remain. No audit record is deleted or rewritten.

As in [tenant audit visibility](../../tenant-admin/get-audit-logs/SPEC.md), the existing schema records UserId rather than role/membership snapshots at event time. Classification uses current actor membership/roles; historical attribution cannot be reconstructed by this query correction. Changes of department/role can therefore change which historical actor rows qualify.

## Implementation and bypass protection

- DepartmentAuditVisibility.ForDepartmentAdmin is a shared IQueryable policy using explicitly scoped actor IDs and excluding higher administrator roles.
- GetDepartmentAuditLogsQueryHandler applies it to DepartmentAdmin/legacy department-scoped callers before business filters, totals and paging. GET /api/department/{departmentId}/logs retains its request/response shape.
- The legacy GetAuditLogsQueryHandler applies the same restriction for department-scoped callers.
- GetTenantAuditLogsQueryHandler now rejects callers other than TenantAdmin/SystemAdmin (retaining the existing Employee denial). DepartmentAdmin cannot use this tenant-wide query to bypass its department scope. Denial uses the existing Result failure transport contract; it is not a new endpoint or permission grant.
- TenantAdmin callers of department queries continue to use TenantAuditVisibility; SystemAdmin support queries retain their existing broader visibility. No SystemAdmin/TenantAdmin audit policy is narrowed by the new department filter.
- Department controller/view description now describes permission-scoped department activity. No model, migration, dependency or audit-write-path change is needed.

## Verification and action record

Authorization: the user's explicit request in chat. Local source/tests/SDD changes only; earlier workspace work was preserved.

The focused command passed **25 tests**:

dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~AuditLogs|FullyQualifiedName~AuditVisibility' --logger 'console;verbosity=normal'

Coverage includes own/local employee activity; higher/mixed-role exclusion; foreign department/tenant actors targeting local data; counts/pagination/search; global and tenant-only background exclusion; department-scoped background retention; inactive member history; claim-to-database membership fallback; cross-department request rejection; legacy-query protection; tenant-route bypass rejection; and the preceding TenantAdmin/SystemAdmin behavior.

API Release build and frontend TypeScript checking passed; existing compiler warnings remain. Backend/frontend diff whitespace checks passed with line-ending notices only. Logs are in the local temporary directory under the department-audit-visibility- prefix. No database migration, audit-data modification, cloud call, configuration/secret edit, commit/push or deployment was performed. Live MySQL/browser acceptance is not claimed.

In the configured environment, compare DepartmentAdmin, TenantAdmin and SystemAdmin reads using local actors, outside actors and a mixed-role actor; confirm hidden events are absent from search and total counts as well as table rows. Try the tenant-wide and legacy paths under DepartmentAdmin to validate the scope boundary with real authorization middleware.

## Activity-list presentation — 2026-12-09

The activity table no longer displays an IP column. Header/data cells were removed and loading/empty/error colspan values adjusted. Backend IP capture, DTOs, stored audit records, filtering, authorization and existing export/detail contracts remain unchanged. Employee activity cards likewise omit their inline IP text. This is presentation-only; it does not implement IP deletion or redaction from every API/detail view. See [UI implementation record](../../user/update-user-profile/UI-SIMPLIFICATION.md).

## EF tenant-model cache correction — 2026-12-10

AppDbContext tenant filters now evaluate the current context’s role/tenant through query parameters, independent of the role that first built the cached EF model. This prevents both inherited foreign-tenant restrictions and missing tenant filters after SystemAdmin/bootstrap initialization. This audit feature’s existing explicit actor/event visibility boundaries remain unchanged. See [correction record](../../system-admin/get-audit-logs/TENANT-SCOPE-CORRECTION.md).
