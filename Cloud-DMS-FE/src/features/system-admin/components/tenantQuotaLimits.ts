export interface TenantQuotaCommitments {
  minimumQuotaBytes?: number | null;
  allocatedToDepartmentsBytes?: number;
  actualStorageUsedBytes?: number;
  allocations?: Array<{ usedBytes: number; allocatedToChildrenBytes: number }>;
}

// Missing additive fields support older responses; malformed limits must not enable reclamation.
const bytes = (value?: number | null) => value == null ? 0
  : Number.isSafeInteger(value) && value >= 0 ? value : Number.MAX_SAFE_INTEGER;

export function minimumTenantQuotaBytes(quota: TenantQuotaCommitments | null): number {
  if (!quota) return 0;
  const allocationFloor = (quota.allocations ?? []).reduce((total, row) =>
    Math.min(Number.MAX_SAFE_INTEGER, total + Math.max(bytes(row.usedBytes), bytes(row.allocatedToChildrenBytes))), 0);
  return Math.max(bytes(quota.minimumQuotaBytes), bytes(quota.allocatedToDepartmentsBytes),
    bytes(quota.actualStorageUsedBytes), allocationFloor);
}
