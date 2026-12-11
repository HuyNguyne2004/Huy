# Request-specific tenant scope and audit classification

Date: 2026-12-10 (Asia/Saigon).

## Authorization and executed scope

User instruction: “Fix the cached tenant filtering and the audit action filter, then update the SDD. Keep the existing audit visibility boundaries for each role.” This authorizes the local source/test/documentation correction, not deployment, data repair or new audit-writing features.

Executed plan: parameterize context tenant scope rather than first-request model constants; retain unrelated query filters; recognize the exact account-profile audit event without letting file resources through; exercise shared-model request sequences, role visibility and MySQL translation; run broader backend regression checks and synchronize SDD. Existing unrelated backend/frontend work was retained.

## Root cause and implementation

The old AppDbContext.ApplyTenantScope read Role/TenantId while building the EF model. It either installed no tenant filters (SystemAdmin/bootstrap first) or installed the first tenant ID as a constant. EF subsequently reused that model for other contexts. This could hide legitimate SystemAdmin records or fail to install a later tenant’s restriction. The system-audit query itself did not disable inherited filters.

The filter model is now installed consistently. It accesses AppDbContext.TenantScopeId and TenantScopeBypassed, which EF evaluates as parameters for the current query/context. SystemAdmin retains unrestricted tenant scope. Tenant-bound actors are restricted to their own tenant, with the existing nullable-TenantId allowance. No-tenant background/bootstrap contexts retain their prior behavior; this is infrastructure scoping, not a replacement for endpoint/handler authorization. No role-specific model-cache key or per-tenant model proliferation is introduced.

The dynamic predicate is AND-composed with any existing filter, so IsStoragePending exclusions on files/folders remain effective even for SystemAdmin. Expressions explicitly target AppDbContext when accessing private scope properties, allowing derived DbContexts to build their models as well.

The audit predicate’s legacy `%File%` exclusion also matched UpdateOwnProfile. The exact pair EntityName=User and Action=UpdateOwnProfile is now recognized as an account event. It still has to pass all actor, tenant/department and other audit exclusions. FileEntry/FileAccess/FileContentVersion/FileUploadSession/Folder/ArchiveMember resources are excluded independently of their action names, so a generic Rename/Copy or misleading profile action cannot expose file-resource activity.

## Visibility boundaries retained

| Caller | Contract |
| --- | --- |
| SystemAdmin system-audit query | Eligible platform/tenant-level events attributed to SystemAdmin or the existing permitted system/unattributed/legacy-global actors; no department-linked events or internal employee/file/share/handover activity. Optional tenant/action/search filters still apply. |
| TenantAdmin | Same-tenant event/actor visibility; exclude SystemAdmin/global elevated and foreign-tenant actors. Existing tenant/department/legacy audit-query protections remain. |
| DepartmentAdmin | Same-tenant/same-department events and actors; exclude SystemAdmin, TenantAdmin and other departments/tenants. Tenant-wide alternate-query bypass remains denied. |
| Employee | Existing denials of system/tenant/department admin audit queries remain. No new audit-query permission is granted. |

Actor classification still uses recorded UserId with current database role/membership, not an immutable role-at-event snapshot. Historical attribution is not reconstructed. No audit rows are modified, deleted or backfilled. The correction restores visibility of eligible stored events; it does not add logging to previously unlogged operations such as storage-provider management.

## Regression evidence

TenantScopeModelCacheTests adds ten cases:

- Warm the model first as bootstrap, SystemAdmin, TenantAdmin, DepartmentAdmin or Employee; query tenant A, tenant B and tenant A again while sharing the same model. Each tenant sees its own rows, and SystemAdmin sees eligible cross-tenant records.
- Preserve nullable-tenant rows and the existing no-tenant worker behavior. Keep pending-file filtering for SystemAdmin while IgnoreQueryFilters remains an explicit separate operation.
- Exercise the actual SystemAdmin, TenantAdmin and DepartmentAdmin audit handlers after model reuse. SystemAdmin receives cross-tenant quota events and its own User profile update; tenant/department handlers continue excluding privileged and foreign actors. FileAccess Rename and FileEntry UpdateOwnProfile remain hidden from the system-audit query.
- Compile MySQL/Pomelo queries after both SystemAdmin-first and tenant-first initialization. Generated SQL uses the current tenant’s parameters and keeps the existing pending-file predicate. ToQueryString performs no live database I/O.

The wider suite initially caught a derived-context property-binding regression in the new expression construction. Binding the expression to the base context resolved it; the final full run restores the prior seven unrelated failures and the existing concurrency tests pass.

## Commands and results

Run from Cloud-DMS:

- `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --logger 'console;verbosity=quiet'` — final run: 1,268 passed, 7 skipped, 7 failed. The seven failures match the previously known two DisplayTime formatting failures, four CreateDepartmentAdminCommandHandler failures and one AccountCreationFolderProvisioning self-setup failure. This is not a green full-suite claim.
- `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~TenantScopeModelCacheTests|FullyQualifiedName~AuditLogsIdorTests|FullyQualifiedName~TenantAuditVisibilityTests|FullyQualifiedName~DepartmentAuditVisibilityTests|FullyQualifiedName~QuotaDecisionConcurrencyTests' --logger 'console;verbosity=quiet'` — 37 passed, 0 failed; focused audit/cache/role-boundary/concurrency verification.
- `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false` — passed, 0 errors; existing compiler warnings remain.
- `git diff --check` — passed; no whitespace errors.

No dependency, DTO, endpoint, schema or migration change is required. Frontend status/IP UI changes and the 100-record fetch limit are unchanged. No live database/browser acceptance, secret/configuration edit, commit, push or deployment was performed. Restart the updated API before verifying the affected audit request; existing stored eligible rows need no data rewrite or database reset.
