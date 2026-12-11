# Storage report correction — implementation record

Date: 2026-12-09 (Asia/Saigon).

## Authorization and executed plan

User instruction: “Now execute the earlier plan to fix Department Admin report numbers for all files in the department and remove ‘Gói STARTER’ from Tenant Admin. Update the SDD as well.” Earlier clarifications confirmed all departmental private/shared files for totals and the TenantAdmin quota-screen badge.

Executed scope: dedicated permission-safe report API; department-wide aggregates; server-side row filtering/sorting/paging; accurate frontend totals and empty/error states; current-page export labeling; badge removal; regression tests and SDD synchronization. Existing unrelated workspace changes were retained. No schema, dependency, configuration, database, cloud, commit or deployment action was included.

## Root causes and correction

The old report treated DepartmentStorageSummaryDto (a paginated file-list response) as TenantStorageSummaryDto, expecting quota/provider fields that were absent. It then counted/summed just the current page, discarded personal files after pagination, substituted 10 GB for zero quota and invented “Google Drive Primary.” Client-only filtering/sorting meant results differed depending on which page was loaded.

GetDepartmentStorageReportQueryHandler now reads authoritative department counters and aggregates all current departmental private/shared FileEntry records. It separately queries the existing restricted row scope. Owner IDs, category/search predicates and deterministic ordering run before SQL pagination. Summary totals and actual provider names do not depend on filters or page. Active-file size is displayed separately from quota-used bytes.

DepartmentStorageReportView uses the new typed client response, resets pagination on filter changes, ignores obsolete responses, shows unavailable metrics with retry on failures and labels CSV export as the current page. TenantQuotaView removes only the plan badge. Existing file-list APIs, mutation permissions, quota allocation/locking, tenant plan data and virus/download controls remain.

## Files and contracts

- Backend: DepartmentFilesController adds GET `/api/department/{departmentId}/reports/storage`; Application/Features/DepartmentAdmin/Queries/GetDepartmentStorageReport defines the query, response and handler; DepartmentStorageReportTests covers behavior and MySQL translation.
- Frontend: DepartmentStorageReportView, tenants/api/fileApi, TenantQuotaView; new report/badge regression suites.
- SDD: storage-report SPEC/IMPLEMENTATION and shared_context. The report is separate from quota-allocation summary endpoints and does not broaden existing private-file access.

## Verification

Commands run from Cloud-DMS:

- `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~DepartmentStorageReportTests|FullyQualifiedName~GetDepartmentFiles|FullyQualifiedName~DepartmentAdminSecurityTests' --logger 'console;verbosity=quiet'` — 39 passed, 0 failed (15 new report tests plus related existing cases).
- `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --no-restore -c Release` — passed, 0 errors; existing warnings remain.

Frontend checks are run from Cloud-DMS-FE:

- `npm.cmd run lint` — passed, no TypeScript errors.
- `npm.cmd test -- src/features/department-admin/views/DepartmentStorageReportView.test.tsx src/features/tenants/views/TenantQuotaView.test.tsx src/features/quota/components/QuotaUiEnhancements.test.tsx src/features/department-admin/DepartmentAdminPortal.test.tsx` — 12 passed, 0 failed; report, badge, quota UI and department-navigation coverage.
- `npm.cmd run build -- --outDir "$env:TEMP/department-report-fe-build"` — passed; existing large-chunk advisory, output outside tracked dist.
- Targeted `git diff --check` checks — no whitespace errors.

MySQL query tests use real Pomelo/MySQL 8.4 translation with suppressed network connections and controlled empty readers, covering search escaping, categories/grouping, provider lookup, paging and projection. Behavior tests use the existing EF InMemory infrastructure. These are not live MySQL/Redis/browser acceptance tests or a claim that unrelated full suites pass.

Manual acceptance after restarting the updated API/frontend: create private employee, manager-private and shared files; open the report across multiple pages; confirm overview counts include private files but their private metadata is absent from rows; check zero quota, multiple providers and filters; verify CSV says current page and TenantAdmin quota view has no plan badge. No migration or database reset is required.
