# Department-wide storage report — 2026-12-09

## User decision and scope

The user confirmed totals should cover **all files in the department**, including private and shared storage. They confirmed that the “Gói STARTER” badge to remove belongs to TenantAdmin → Hạn mức & Duyệt Quota. They then explicitly instructed execution and SDD synchronization.

This correction separates department-wide statistics from the permission-restricted file list. It does not grant DepartmentAdmin access to another employee’s private file metadata, downloads or deletion. The earlier profile/audit UI changes and held virus-control removal are separate tasks; virus/download policies remain unchanged.

## Business rules

1. Count each active, non-deleted, non-storage-pending FileEntry once. Count personal files charged to the department and files in its shared drive. Ordinary folder containers, ZIP member rows and historical versions are not additional active files. A ZIP-backed folder/batch package is one file/package record.
2. Department attribution is explicit: shared drive owner equals Department.Id; personal file OwningDepartmentId equals Department.Id, falling back to legacy DepartmentId when OwningDepartmentId is null. Always constrain TenantId. Do not derive historical file ownership from the uploader’s current department.
3. Return the department’s authoritative QuotaBytes and UsedBytes without rounding to GB or replacing zero. AvailableBytes = max(0, QuotaBytes - UsedBytes). UsagePercentage uses the same quota-counter basis, rounded to two decimals, or zero when quota is zero.
4. ActiveFileBytes is the sum of current active FileEntry.SizeBytes (stored/compressed size), independent of pages and filters. Quota UsedBytes can differ from active-file bytes because it follows existing storage/quota accounting. Display both with distinct labels; do not overwrite counters or sum user allocations as physical usage.
5. Provider names come from providers referenced by active departmental files or positive department-level allocations. Deduplicate by provider ID. Empty data produces “Chưa có kho lưu trữ”; there is no fabricated Google Drive name, cloud quota or 10 GB capacity.
6. Overview totals/providers cover the whole department and are invariant under row pagination/search/category/owner/sort. No row filter changes a department quota counter.
7. Detailed rows preserve the existing department-list scope: Kho chung plus the caller’s own personal files in this department. They do not return other employees’ private file names/IDs/storage keys. Download/delete continue through existing authorized endpoints; this report introduces no mutation permission.
8. Owner selectors use stable owner IDs, not display-name matching. Search, owner and category filtering and deterministic sorting happen in SQL before Skip/Take. Category counts apply to accessible rows after search/owner filtering, before the selected category; uploader choices are drawn from accessible files. Both are independent of the current page.
9. CSV export is explicitly **the current page** of accessible, filtered/sorted rows. It is not a whole-department export of private file data.

## API and architecture

GET `/api/department/{departmentId}/reports/storage`

- Authentication and DepartmentAdmin role required at the controller.
- Handler requires an authenticated actor whose tenant/department matches the requested active department and active tenant. It also checks the active persisted user still belongs to that tenant/department and retains DepartmentAdmin role membership. Foreign departments/tenants, employees, inactive or revoked leaders fail closed.
- Inputs: pageNumber >= 1; pageSize 1–100; searchTerm up to 1000 characters; optional ownerId GUID; category `all|docs|media|data|archive`; sortOrder `newest|oldest|size_desc|size_asc`. Reject invalid values and paging-offset overflow. Escape LIKE wildcards in search. Request cancellation is forwarded.
- Response: standard Result envelope containing `summary`, `files`, filtered accessible `totalCount`, `pageNumber`, `pageSize`, `hasMore`, `categoryCounts`, `uploaders`.
- Summary: quotaBytes, usedBytes, availableBytes, usagePercentage, activeFileCount, activeFileBytes, providers [{ id, name }].
- Files retain FileEntryDto shape. Category uses logical name/MIME; ZIP folder/batch packages remain archive category. ZIP-single files can be categorized by their original logical extension. No content preview, extraction or Google Drive requests occur while reading this report.

Implementation uses a dedicated GetDepartmentStorageReportQuery/handler in Application and a new read action in DepartmentFilesController. Existing `/department/{id}/files` and quota-allocation/locking handlers are unchanged. No schema, migration or new dependency is needed.

## Frontend behavior

DepartmentStorageReportView uses the dedicated endpoint instead of treating the file-list DTO as a quota summary. It renders department totals separately from accessible-row pagination and removes page-derived and fake-capacity fallbacks. Initial/reload states use unavailable indicators; errors explain that metrics are unavailable and offer retry. Request sequence guards prevent older responses from overwriting a newer filter selection. Filter changes reset the page; upload/delete/manual refresh reload the report through the existing flows. No periodic polling is introduced.

TenantQuotaView no longer renders the plan badge, including “Gói STARTER.” Tenant plan data, backend subscription behavior and unrelated quota calculations are not removed by this presentation change.

## Acceptance and implementation record

Regression coverage: totals across multiple pages; private/shared file inclusion in aggregates; private metadata exclusion from rows; other tenant/department exclusion; binned/deleted/pending exclusion; ZIP package counting; zero quota/empty data; multiple provider names; owner/category/sort before pagination; persisted-role and membership checks; invalid input; MySQL compilation of search/category/grouping queries; frontend unavailable/retry behavior and badge absence.

Commands and final verification evidence are recorded in [IMPLEMENTATION.md](IMPLEMENTATION.md). Tests using intercepted MySQL readers exercise real query translation but are not a live database test. No user database/cloud operation, commit, push or deployment is part of this correction.
