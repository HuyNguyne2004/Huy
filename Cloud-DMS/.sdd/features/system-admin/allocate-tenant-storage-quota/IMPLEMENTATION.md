# Tenant quota editor correction — 2026-12-06

> Superseded reduction policy, 2026-12-10: the earlier advisory-only behavior below is historical. The user now requires protecting quota already assigned to departments. The current SPEC and the floor-enforcement record below take precedence; unrelated refresh/zero/empty behavior remains.

## Authorization and scoped plan

User instruction: “I accept your recommendations. Fix the quota refresh and zero/empty input issues together, keep the existing backend quota-locking behavior, and update the SDD.”

The approved local work is to refresh the shared Provider pool when opening another Tenant and after quota writes, distinguish an empty draft from explicit zero, preserve byte precision, validate the API input boundary, and document/test those behaviors. Preserve existing grant/reduce transactions, allocation capacity checks, lock monitoring and role authorization. No live database changes, dependency changes, commits or deployment are included.

The plan was executed as: isolate Tenant/provider-scoped editor state; make refresh awaited and stale-response-safe; add empty/zero handling; add nonnegative required API validation; verify existing reduction/locking paths; synchronize this SPEC, its context, availability arithmetic documentation and shared context.

## Root causes and implementation

1. The old availability effect depended only on Provider ID, so switching between Tenants on the same Provider reused old capacity. `useTenantQuotaEditor` now scopes quota, draft and availability to Tenant/provider context and refetches on open/reopen/change. Sequence guards ignore superseded responses and saves from earlier editor generations.
2. Availability was rounded to GB for validation and UI fallback capacity was invented on failure. Validation now compares integer bytes, preserves the original quota exactly and requires confirmed capacity for increases.
3. The shared numeric input displayed `value || ''`, hiding zero; clearing it emitted numeric zero. It now displays zero, with an opt-in `onEmpty` callback for an independent blank draft and an opt-in precision-preserving unit conversion. Existing numeric callbacks remain supported for other callers. The Tenant editor rejects blank, negative and invalid values.
4. Successful writes started unawaited refreshes and skipped the filtered Tenant list. The editor now awaits quota reload, current Provider availability and the parent refresh. SystemAdminPortal refreshes dashboard/Provider summaries before restoring the filtered paginated list, and propagates refresh failures. Tenant/provider query wrappers support an opt-in strict mode so network errors and malformed responses cannot silently become successful empty-list refreshes; existing callers retain their previous fallback behavior. Successful writes with incomplete refresh display a saved-with-warning state; subsequent increases require quota reload.
5. The API's non-nullable total defaulted missing quotaBytes to zero. Nullable input with constructor-parameter Required/Range annotations and an explicit action guard now rejects missing/null/negative values with 400. Explicit zero remains valid. Tests exercise MVC record validation metadata, rather than relying only on property reflection.
6. The old frontend minimum and historical SPEC prohibited reductions below usage/child commitments. The editor now warns and allows existing backend reduction/lock handling. Neither quota allocation nor lock services were modified. A Provider selection applies to an increase; a reduction can reclaim allocations across Providers under existing rules.

## Changed components

- Frontend `src/features/system-admin/components/useTenantQuotaEditor.ts` and `TenantDetailsModal.tsx`.
- Frontend `src/components/common/QuotaUnitInput.tsx` and `src/features/system-admin/SystemAdminPortal.tsx`; `src/features/system-admin/api/systemAdminQueries.ts` adds opt-in strict refresh reads.
- Backend `src/CleanArchCqrs.API/Controllers/Admin/TenantQuotaController.cs` (request validation and target extraction only).
- New frontend input/editor/portal regression tests and backend `tests/CleanArchCqrs.Tests/Quota/TenantQuotaControllerTests.cs`.
- This feature SPEC/CONTEXT, adjacent available-quota SPEC and `.sdd/shared_context.md`.

## Verification action record

Commands ran locally from the relevant repository root, with no dependency restore or live database writes:

| Check | Exact command | Result |
| --- | --- | --- |
| Frontend regression and existing quota UX | `npm.cmd test -- src/features/system-admin/components/useTenantQuotaEditor.test.tsx src/components/common/QuotaUnitInput.test.tsx src/features/system-admin/SystemAdminPortal.quota.test.tsx src/features/system-admin/api/systemAdminQueries.quota.test.ts src/features/quota/components/QuotaUiEnhancements.test.tsx` | 26 passed, 0 failed |
| Frontend types | `npm.cmd run lint` | Passed |
| Frontend build, output outside tracked dist | `npm.cmd run build -- --outDir "$env:TEMP/quota-editor-build"` | Passed; large-chunk advisory |
| Backend controller, allocation, capacity and locking | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore --filter 'FullyQualifiedName~TenantQuotaControllerTests\|FullyQualifiedName~QuotaAllocationServiceTests\|FullyQualifiedName~ProviderCapacityTests\|FullyQualifiedName~QuotaLock' --logger 'console;verbosity=quiet'` | 82 passed, 0 failed |
| API Release build | `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false` | Passed, 0 warnings/errors |

The backslashes before filter pipes in the Markdown table escape the table delimiter; the actual shell filter uses literal `|` inside its quoted argument. Targeted diffs were checked for whitespace errors.

Tests cover shared-provider tenant switching after pool increases/decreases, obsolete requests, raw-byte limits, zero/reset/blank, duplicate saves, unavailable capacity, failed writes, incomplete refresh, filtered-list refresh, strict query error/malformed-payload propagation, actual MVC record validation, delta routing and existing below-allocation reductions/locks.

## Limits and handoff

- These are selected local automated suites, not a claim that the full repository suite is green. Earlier unrelated test failures are outside this correction.
- Network calls are mocked in frontend tests; backend allocation tests use the existing test infrastructure. Live browser + MySQL/Redis acceptance and simultaneous administrators were not exercised. Existing backend checks remain authoritative if another session changes capacity after the UI fetch.
- No schema/migration, cloud object, database account, secret or configuration was changed. Unrelated work already present in both repositories was retained.
- No polling, cross-session updates or new quota-locking rules were introduced. Runtime behavior can be manually checked by changing Tenant A up/down, opening Tenant B on the same Provider, then trying blank and explicit zero; reductions can activate the existing quota locks.
- Local implementation and SDD synchronization are complete within the user's instruction. Deployment remains a separate action. Historical draft review blocks in the original SDD are not represented as newly approved documents.

## Tenant reduction floor enforcement — 2026-12-10

The user requested investigating and preventing SystemAdmin reclaiming quota already given to a department, and confirmed the example of a successful Tenant 100 GB → 20 GB save while a department already holds 50 GB. The current normal service path already rejects below-allocation reductions when cached counters are correct. Local reproduction identified gaps when AllocatedToChildrenBytes is stale, or a legacy Department.QuotaBytes budget has no matching child allocations. Three regression cases failed before the change. This is a demonstrated code/data-integrity gap; the deployed tenant's precise row state/version was not read, so its exact historical cause is not asserted.

Shadow plan / action record:

1. Harden QuotaAllocationService.ReduceAsync before changing any rows. Per-root free bytes use Granted minus the maximum of UsedBytes, cached AllocatedToChildrenBytes and actual child GrantedBytes. Include tracked new child allocations when grant/reduce share one unit of work. The tenant-wide reduction is also bounded by Department.QuotaBytes totals and Tenant.StorageUsedBytes, so missing child rows do not free a department's recorded budget. Use the same capacity calculation for GetReducibleBytesAsync.
2. Preserve existing caller-owned Serializable transactions, allocation Version concurrency tokens, LIFO reduction order, capacity checks and lock monitoring. Both SystemAdmin PUT total and POST reduce route through the protected service. Denial raises the existing safe BusinessRuleException/HTTP 400 before mutation, audit success, history or notification. Do not shrink child budgets automatically or reconcile historical data silently.
3. GET tenant quota returns additive computed minimumQuotaBytes through the existing allocation service. Write/older responses may omit it/null; frontend refreshes GET after save. No database column or migration is needed.
4. useTenantQuotaEditor blocks reductions below the protected minimum and shows the minimum instead of advisory-only lock text. It uses server minimum plus department/usage/per-allocation fallback bounds. Zero remains a valid draft and may save only when there are no protected obligations. Increases keep the existing provider-capacity requirements. Existing empty-input, exact-byte, stale-response and refresh behavior stays.
5. The alternate AllocateQuotaModal also bounds reduction and re-reads current quota before writing. A changed department budget after opening cannot pass the client precheck. The backend still rechecks inside its write transaction for the final concurrent-state boundary. Read failures do not fabricate reclaimable quota.

Verification:

- 69 backend tests passed across QuotaAllocationServiceTests, QuotaLockMonitorTests and QuotaLockWiringTests. Added cases cover stale cached parent counters on one/multiple providers, missing legacy child rows, GET minimum, denial of 100 → 20 with 50 assigned, acceptance of exactly 100 → 50, and denial of one more byte. Rejected requests leave allocation grants/versions and department budgets unchanged.
- 18 frontend tests passed across useTenantQuotaEditor, AllocateQuotaModal.floor and SystemAdminPortal.quota. Covers both editors, the reported example, exact floor, explicit zero with/without commitments, server/per-provider floor, a changed allocation after opening, exact bytes, stale responses and existing save/refresh behavior.
- npm.cmd run lint and production build to temporary output passed; build retains the existing large-chunk advisory. Targeted diff whitespace checks passed. Earlier failed full-suite cases were not revisited by this focused correction.

No live database, historical budget, configuration, credentials, cloud data, migration, commit or deployment was changed. Existing inconsistent tenant quotas are protected from further reductions but are not automatically repaired. Real MySQL concurrent-administrator acceptance remains external; unit tests use the repository's existing test infrastructure, and frontend network calls are mocked.
