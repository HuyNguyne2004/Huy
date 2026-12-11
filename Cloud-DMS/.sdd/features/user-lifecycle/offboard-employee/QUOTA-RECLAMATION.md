# Employee quota reclamation and upload cancellation

Date: 2026-11-26 (Asia/Saigon). Status: implemented locally; MySQL runtime acceptance blocked by unavailable Docker daemon. The user explicitly accepted the proposed code-change plan and requested execution. Final human acceptance has not been supplied.

## Business contract

Removing an employee must make unused personal allocation reusable by the department. Retained work remains charged in DepartmentShared. Example: a 10 GiB personal allocation with 2 GiB charged data returns 8 GiB for allocation and retains 2 GiB for the handover. Empty, fully used and over-quota accounts preserve existing data and do not invent capacity. All byte amounts retain current ZIP physical-size accounting, including existing trash/version/staging rules; retained physical versions must not be double-counted as logical current files.

The allocation ledger is authoritative. ReclaimEmployeeAsync shrinks each user leaf only by max(0, GrantedBytes - UsedBytes), decreases its department parent's AllocatedToChildrenBytes by the same amount, increments concurrency versions and transfers the remaining leaf to DepartmentShared. Provider/root/file references are preserved. Invalid department/provider/root relationships or insufficient parent counters fail for reconciliation. Generic TransferOwnerAsync keeps its prior full-transfer semantics for other lifecycle flows. Unsaved allocations from shared-link materialization are included when merging; unsaved quota changes must not be overwritten by relational reloads.

## Cancellation and concurrency

- UploadSessionCancellation conditionally claims Pending/Completing sessions and marks QuotaReleasedAt in the same transaction as logical refunds. Retries and competing abort/recovery calls cannot refund twice. Completed sessions are never cancelled/refunded.
- Preserve ReservedBytes, QuotaReservedBytes and ProviderReservedBytes. Physical provider/staging charges remain held until cleanup succeeds, then StorageReservationReleasedAt guards their single release. StorageCleanedAt means confirmed cleanup, never an attempted cleanup. Failed attempts remain retryable; UpdatedAt provides fair recovery ordering.
- Cleanup uses a persisted server-resolved CleanupObjectKey when available, otherwise provider resolution; it refuses to delete a referenced content-version object. A false delete response does not mark cleanup successful. Old terminal rows without refund markers have ambiguous history and are not automatically refunded.
- User row locks fence revocation against begin and final publication. Upload paths lock actor/quota-owner users in deterministic order and recheck authorization. Offboarding cancels sessions initiated by the user or charging that user's quota. A completion committed before cancellation remains data; cancellation winning prevents subsequent publication.
- RevokeUserAccessAsync joins the caller transaction; it flushes inactive user state and refund accounting inside it, without committing it. With no caller transaction, it opens its own atomic transaction. Provider network cleanup occurs outside these accounting transactions.
- Legacy QuotaReservations retain their positive SizeBytes and transition to Released. Their row alone is not proof of an additional independently charged allocation; never refund them a second time merely because a multipart session also exists. Historical legacy discrepancies require review.

## API and frontend

OffboardEmployeeResultDto retains ReclaimedQuotaBytes as the previous personal-quota figure for compatibility. New ReturnedQuotaBytes is the reusable allocation returned by this operation. RetainedQuotaBytes includes the remaining transferred grant plus materialized-link quota. ReleasedUploadReservationBytes reports logical upload quota refunded in this operation, separately from provider/staging charges awaiting cleanup. The employee result screen displays returned and retained amounts separately and no longer promises 100% reusable capacity. Existing portal success handling refreshes employee/quota data. Sharing, ZIP metadata, handover tree and Viewer restrictions are unchanged.

Implementation locations:
- Application/Features/Quota/Allocation/QuotaAllocationService.cs: employee-specific reclamation and audit.
- Application/Features/Files/Commands/BeginMultipartUpload/UploadSessionCancellation.cs and UploadLifecycleFence.cs: refund/cleanup and user fencing.
- Infrastructure/Services/DataHandoverEngine.cs, Infrastructure/Workers/MultipartUploadRecoveryWorker.cs, MultipartUploadService.cs: shared cancellation integration.
- OffboardEmployeeCommandHandler/ResultDto and frontend OffboardEmployeeModal/types: orchestration and truthful result fields.

## Schema and rollout

Migration 20261126101915_AddUploadReservationReleaseMarkers adds three nullable fields to FileUploadSessions: QuotaReleasedAt, StorageReservationReleasedAt and CleanupObjectKey. It has been generated, not applied to the user's database. Apply the migration with the normal migration-only configuration before starting updated application code. No existing terminal row is automatically classified as refunded or unrefunded.

For local EF tooling, set CLOUD_DMS_MIGRATION_CONNECTION to your local migration connection through your normal secret/configuration mechanism, then run:

    dotnet ef database update --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API --context AppDbContext

Do not modify previous migrations or zero aggregate counters to force apparent availability. Restart API/frontend together after migration.

## Historical reconciliation

scripts/maintenance/offboarding-quota-report.sql is read-only and tenant-scoped (NULL selects nothing). Review inactive-user/offboarding audit evidence, allocation roots and all current charge sources. Unused shared quota can be intentionally allocated; a positive difference is a candidate, not proof of a leak.

scripts/maintenance/offboarding-quota-repair.sql is a targeted grant-only repair template. It requires explicit reviewed tenant/allocation/actor/operation IDs, expected values/version and a return amount; changes are audited and guarded against repeat operation IDs. It preserves used bytes and provider/root relationships and defaults to ROLLBACK for review. Use a maintenance window; commit only a reviewed operation with the expected two allocation rows changed. It does not repair ambiguous legacy upload refunds or physical storage counters. Neither script has been run against user data; SQL runtime validation awaits MySQL availability.

## Verification and limits

Local tests cover empty/partially/full/over-quota reclamation, repeat reclamation, provider-specific returned capacity, reuse by another employee, actual CreateEmployee invitation handler with real quota allocation, exactly-once cancellation, held charges on failed deletion, successful cleanup/retry and protected completed/legacy terminal sessions. Frontend regression checks distinguish the returned 8 GiB from a previous 10 GiB grant and retained 2 GiB.

MySQL integration tests in OffboardingQuotaIntegrationTests cover simultaneous cancellation, transaction rollback, positive legacy reservation constraints and inactive-user fencing. Their project builds, but test fixture initialization is blocked: Docker's dockerDesktopLinuxEngine pipe is unavailable. They must run successfully before deployment; in-memory tests do not certify database races or SQL constraints.

AI recommendation: complete MySQL/live acceptance, apply the generated migration through normal operations, then review the tenant-scoped historical report before any repair. No database, remote storage or secret values were changed, and no commit/push/deployment was performed.

## Final local verification record

- Backend CleanArchCqrs.Tests: 1072 passed, 7 existing skips, 0 failures.
- Backend CloudDms.UnitTests: 131 passed, 0 failures.
- Frontend: 142 passed across 22 files; lint and production build passed (output under the temporary directory, existing bundle-size warning).
- Integration project builds with 0 warnings/errors. The 3 OffboardingQuotaIntegrationTests were attempted and all failed during fixture startup because dockerDesktopLinuxEngine was unavailable; no MySQL assertions ran.
- Both repository diffs pass git diff --check. Existing ZIP-only changes were preserved.
- No migration, repair SQL or data cleanup was executed against user data.

Pending environment check once Docker is running:

    dotnet test tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --filter FullyQualifiedName~OffboardingQuotaIntegrationTests
