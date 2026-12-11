# Department quota reduction protection

Date: 2026-12-10 (Asia/Saigon). Status: implemented locally.

## Authorization and scope

The user requested applying SystemAdmin's tenant-reduction protection to TenantAdmin: quota assigned to employees or Kho chung must not be reclaimed by reducing the parent department. This authorizes local backend/frontend fixes, regression tests and documentation. No live database repair, migration, deployment, credentials or cloud-data changes were performed.

## Business behavior

For a department holding 100 GB, with 30 GB assigned to members and 20 GB to Kho chung, reducing to 20 GB is denied; reducing to exactly 50 GB is permitted when no additional usage/provider constraints apply. Reclaim employee/shared quotas through their own authorized flows first. A parent reduction never shrinks child quotas, deletes content or grants another role access.

Preserve total- and provider-scoped semantics. Total reductions use the maximum of actual usage and protected child commitments per allocation. The existing conservative provider rule additionally subtracts UsedBytes separately; it is retained, not relaxed by this fix. A selected provider's committed quota cannot be reclaimed using spare quota on another provider.

## Findings and execution record

The normal allocation service already checked cached AllocatedToChildrenBytes. As in the preceding tenant correction, stale counters or missing legacy allocation rows could omit committed child quota. The total-quota UI previously checked only physical usage and how much quota existed on the selected source; it did not protect all employee/shared commitments. Provider GET and preflight independently calculated cached-only limits.

1. Extend the shared reduction-capacity calculation to Department. Independently read actual child allocation GrantedBytes (User/DepartmentShared), including tracked new children. Also protect UserStorageQuota.QuotaBytes totals plus Department.SharedQuotaBytes and department UsedBytes. Preserve legacy quota rows with null DepartmentId by resolving their user's department. These checks are conservative and do not silently repair counters or historical budgets.
2. Route ReduceAsync/SetTotalAsync and ReduceOnProviderAsync through this capacity guard. Provider reductions preserve their separate UsedBytes subtraction and are bounded by the department-wide budget as well. Existing Serializable transactions, allocation Version concurrency tokens, FIFO grants/LIFO reductions, parent-return accounting, authorization and quota-lock monitors remain.
3. Add GetReducibleByProviderAsync to IQuotaAllocationService. The provider GET query and write preflight use it, so displayed and enforced per-provider floors share the guarded calculation. GET also returns additive computed minimumTotalQuotaBytes, including legacy budgets even when current parent quota is already too low. No persistent column/schema change.
4. The total editor reads current protected limits on open and on department/tenant changes, ignores stale requests, shows the protected minimum and blocks reductions while loading/failed. A retry is offered; increases retain existing capacity rules. Selected-provider reductions use that source's server reducible bytes. The provider panel uses row bounds plus the total minimum to prevent combined reductions across multiple rows from consuming a department-wide commitment.
5. Keep response errors safe and actionable. Denied reductions leave children unchanged and do not produce success audit/history/notifications. The existing caller-owned transaction rolls back a failed multi-provider batch, including any earlier staged reductions.

## Verification

- 102 backend tests passed across QuotaAllocationServiceTests, DepartmentByProvider, AllocateDepartmentStorageQuotaCommandHandlerTests, QuotaLockMonitorTests and QuotaLockWiringTests. Added total/provider cases cover real employee + shared grants with a stale cached parent counter, missing legacy child allocations, exact floor acceptance, one-byte over-reduction denial and GET/write consistency. Existing tenant-protection tests remain green.
- 23 frontend tests passed across AllocateDepartmentQuotaModal, DepartmentQuotaByProviderPanel, useTenantQuotaEditor and AllocateQuotaModal.floor. Covers total/provider employee/shared floors, exact boundary, failure to load limits, combined multi-provider reductions, previous source-selection behavior and retained SystemAdmin protection. Updated the department modal test's obsolete context mock to the actual TenantAdminContext; no runtime context was changed.
- npm.cmd run lint passed. Production build to temporary output passed with the existing large-chunk advisory; targeted diff whitespace checks passed. The final seven TenantAdmin editor tests were rerun after the last UI validation/text changes and passed.

Frontend requests are mocked and backend tests use the existing local test infrastructure. Live MySQL concurrent-administrator acceptance was not performed. Existing inconsistent database quotas were not automatically rewritten. Both API and frontend must be deployed together to expose the new computed floor; backend guards remain authoritative if UI data becomes stale.
