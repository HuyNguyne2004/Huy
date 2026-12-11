import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useTenantQuotaEditor } from './useTenantQuotaEditor';
import { SystemTenant } from '../types';
import { UNIT_BYTES } from '@/utils/quotaUnitUtils';

const api = vi.hoisted(() => ({ quota: vi.fn(), providers: vi.fn(), available: vi.fn(), save: vi.fn() }));
vi.mock('@/features/tenants/api', () => ({ getTenantStorageQuota: api.quota }));
vi.mock('../api/systemAdminQueries', () => ({ getStorageProvidersApi: api.providers, getStorageProviderAvailableQuotaApi: api.available }));
vi.mock('../api/systemAdminCommands', () => ({ allocateTenantStorageQuotaApi: api.save }));
const GB = UNIT_BYTES.GB;
const tenant = (id: string) => ({ id, status: 'Active' } as SystemTenant);
const quota = (bytes = 10 * GB, id = 'A') => ({ tenantId: id, storageQuotaBytes: bytes, storageProviderId: 'P', allocatedToDepartmentsBytes: 9 * GB, actualStorageUsedBytes: 8 * GB });
const pool = (bytes = 5 * GB) => ({ totalCapacityBytes: 100 * GB, cloudFreeBytes: 80 * GB, alreadyAllocatedBytes: 100 * GB - bytes, availableToAllocateBytes: bytes });
function deferred<T>() { let resolve!: (value: T) => void; const promise = new Promise<T>(r => { resolve = r; }); return { promise, resolve }; }
async function ready(result: { current: ReturnType<typeof useTenantQuotaEditor> }) { await waitFor(() => expect(result.current.providerAvailable).not.toBeNull()); }

describe('tenant quota editing', () => {
  beforeEach(() => {
    vi.resetAllMocks();
    api.quota.mockImplementation(async id => quota(10 * GB, id));
    api.providers.mockResolvedValue([{ id: 'P', name: 'Drive' }]);
    api.available.mockResolvedValue(pool());
    api.save.mockImplementation(async (id, request) => quota(request.quotaBytes, id));
  });

  it.each([2 * GB, 8 * GB])('refetches shared-provider availability on reopening another tenant (%s)', async remaining => {
    const { result, rerender } = renderHook(({ selected }) => useTenantQuotaEditor(selected), { initialProps: { selected: tenant('A') as SystemTenant | null } });
    await ready(result);
    rerender({ selected: null });
    api.available.mockResolvedValue(pool(remaining));
    rerender({ selected: tenant('B') });
    await waitFor(() => expect(result.current.providerRemainingBytes).toBe(remaining));
    expect(api.available).toHaveBeenCalledTimes(2);
    expect(result.current.realQuota?.tenantId).toBe('B');
  });

  it('ignores a late availability response from the previous tenant', async () => {
    const slow = deferred<ReturnType<typeof pool>>(); api.available.mockReturnValueOnce(slow.promise);
    const { result, rerender } = renderHook(({ selected }) => useTenantQuotaEditor(selected), { initialProps: { selected: tenant('A') } });
    await waitFor(() => expect(api.available).toHaveBeenCalledTimes(1));
    rerender({ selected: tenant('B') }); await ready(result);
    await act(async () => { slow.resolve(pool(99 * GB)); });
    expect(result.current.providerRemainingBytes).toBe(5 * GB);
  });

  it('preserves an initial zero and reset, rejects blank and negative values', async () => {
    api.quota.mockResolvedValue(quota(0));
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A'))); await ready(result);
    expect(result.current.quotaValue).toBe(0);
    act(() => result.current.setQuotaValueAndUnit(null, 'GB'));
    expect(result.current.canSave).toBe(false);
    await act(async () => result.current.handleSaveQuota()); expect(api.save).not.toHaveBeenCalled();
    act(() => result.current.setQuotaValueAndUnit(-1, 'GB')); expect(result.current.canSave).toBe(false);
    act(() => result.current.handleResetQuota()); expect(result.current.quotaValue).toBe(0);
  });

  it('allows explicit zero when nothing is used or allocated, then awaits pool and parent refresh', async () => {
    const empty = (bytes: number) => ({ ...quota(bytes), allocatedToDepartmentsBytes: 0, actualStorageUsedBytes: 0 });
    api.quota.mockResolvedValue(empty(10 * GB));
    const updated = deferred<void>(), refresh = deferred<ReturnType<typeof pool>>();
    const onUpdated = vi.fn(() => updated.promise);
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A'), onUpdated)); await ready(result);
    api.quota.mockResolvedValue(empty(0)); api.available.mockReturnValueOnce(refresh.promise);
    act(() => result.current.setQuotaValueAndUnit(0, 'GB')); expect(result.current.canSave).toBe(true);
    let saving!: Promise<void>; act(() => { saving = result.current.handleSaveQuota(); });
    await waitFor(() => expect(api.available).toHaveBeenCalledTimes(2));
    expect(result.current.isSavingQuota).toBe(true); expect(onUpdated).not.toHaveBeenCalled();
    await act(async () => { refresh.resolve(pool(15 * GB)); });
    await waitFor(() => expect(onUpdated).toHaveBeenCalledWith('A', 0));
    expect(result.current.isSavingQuota).toBe(true);
    await act(async () => { updated.resolve(); await saving; });
    expect(result.current.quotaValue).toBe(0); expect(result.current.providerRemainingBytes).toBe(15 * GB);
    expect(api.save).toHaveBeenCalledWith('A', { storageProviderId: 'P', quotaBytes: 0 });
  });

  it('blocks 100 GB to 20 GB when 50 GB is already assigned to a department, and allows the exact floor', async () => {
    api.quota.mockResolvedValue({ ...quota(100 * GB), allocatedToDepartmentsBytes: 50 * GB, actualStorageUsedBytes: 0 });
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A'))); await ready(result);
    act(() => result.current.setQuotaValueAndUnit(20, 'GB'));
    expect(result.current.minAllowedBytes).toBe(50 * GB);
    expect(result.current.isBelowMin).toBe(true); expect(result.current.canSave).toBe(false);
    await act(async () => result.current.handleSaveQuota());
    expect(api.save).not.toHaveBeenCalled(); expect(result.current.quotaErrorMessage).toContain('phòng ban');
    act(() => result.current.setQuotaValueAndUnit(50, 'GB')); expect(result.current.canSave).toBe(true);
    act(() => result.current.setQuotaValueAndUnit(0, 'GB')); expect(result.current.canSave).toBe(false);
  });

  it('honors the server floor and distinct per-provider commitments rather than only aggregate usage', async () => {
    api.quota.mockResolvedValue({ ...quota(100 * GB), allocatedToDepartmentsBytes: 0, actualStorageUsedBytes: 30 * GB,
      minimumQuotaBytes: 70 * GB, allocations: [
        { usedBytes: 0, allocatedToChildrenBytes: 40 * GB }, { usedBytes: 30 * GB, allocatedToChildrenBytes: 0 },
      ] });
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A'))); await ready(result);
    expect(result.current.minAllowedBytes).toBe(70 * GB);
    act(() => result.current.setQuotaValueAndUnit(69, 'GB')); expect(result.current.canSave).toBe(false);
    act(() => result.current.setQuotaValueAndUnit(70, 'GB')); expect(result.current.canSave).toBe(true);
  });

  it('uses exact bytes for limits and preserves an existing fractional quota', async () => {
    api.quota.mockResolvedValue(quota(GB + 123)); api.available.mockResolvedValue(pool(Math.floor(0.4 * GB)));
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A'))); await ready(result);
    expect(result.current.targetQuotaBytes).toBe(GB + 123); expect(result.current.isChanged).toBe(false);
    act(() => result.current.setQuotaValueAndUnit(1.5, 'GB')); expect(result.current.canSave).toBe(false);
    act(() => result.current.setQuotaValueAndUnit(1.3, 'GB')); expect(result.current.canSave).toBe(true);
  });

  it('blocks increases without real availability but still allows reductions', async () => {
    api.available.mockRejectedValue(new Error('offline'));
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A')));
    await waitFor(() => expect(result.current.availabilityError).toContain('offline'));
    act(() => result.current.setQuotaValueAndUnit(11, 'GB')); expect(result.current.canSave).toBe(false);
    act(() => result.current.setQuotaValueAndUnit(9, 'GB')); expect(result.current.canSave).toBe(true);
  });

  it('reports a persisted save separately from a failed refresh and requires reload for increases', async () => {
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A'), async () => { throw new Error('refresh'); })); await ready(result);
    api.quota.mockResolvedValue(quota(9 * GB));
    act(() => result.current.setQuotaValueAndUnit(9, 'GB'));
    await act(async () => result.current.handleSaveQuota());
    expect(result.current.quotaSuccessMessage).toBeTruthy(); expect(result.current.quotaErrorMessage).toContain('đã được lưu');
    act(() => result.current.setQuotaValueAndUnit(10, 'GB')); expect(result.current.canSave).toBe(false);
    act(() => result.current.retry()); await ready(result);
    act(() => result.current.setQuotaValueAndUnit(10, 'GB')); expect(result.current.canSave).toBe(true);
  });

  it('clears stale capacity if the availability refresh fails after a save', async () => {
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A'))); await ready(result);
    api.quota.mockResolvedValue(quota(9 * GB)); api.available.mockRejectedValueOnce(new Error('offline'));
    act(() => result.current.setQuotaValueAndUnit(9, 'GB'));
    await act(async () => result.current.handleSaveQuota());
    expect(result.current.quotaValue).toBe(9); expect(result.current.providerAvailable).toBeNull();
    expect(result.current.quotaErrorMessage).toContain('đã được lưu');
    act(() => result.current.setQuotaValueAndUnit(10, 'GB')); expect(result.current.canSave).toBe(false);
  });

  it('does not permit saving when the current quota could not be loaded', async () => {
    api.quota.mockResolvedValue(null);
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A')));
    await waitFor(() => expect(result.current.quotaErrorMessage).toContain('Không thể tải quota'));
    act(() => result.current.setQuotaValueAndUnit(0, 'GB'));
    await act(async () => result.current.handleSaveQuota()); expect(api.save).not.toHaveBeenCalled();
    expect(result.current.canSave).toBe(false);
  });

  it('reports a failed write without claiming success or changing the confirmed quota', async () => {
    const { result } = renderHook(() => useTenantQuotaEditor(tenant('A'))); await ready(result);
    api.save.mockRejectedValueOnce(new Error('capacity changed'));
    act(() => result.current.setQuotaValueAndUnit(11, 'GB'));
    await act(async () => result.current.handleSaveQuota());
    expect(result.current.quotaErrorMessage).toBe('capacity changed'); expect(result.current.quotaSuccessMessage).toBeNull();
    expect(result.current.realQuota?.storageQuotaBytes).toBe(10 * GB);
  });

  it('ignores an earlier tenant write after switching and prevents duplicate submits', async () => {
    const write = deferred<ReturnType<typeof quota>>(); api.save.mockReturnValue(write.promise);
    const { result, rerender } = renderHook(({ selected }) => useTenantQuotaEditor(selected), { initialProps: { selected: tenant('A') } }); await ready(result);
    act(() => result.current.setQuotaValueAndUnit(9, 'GB'));
    let saving!: Promise<void>;
    act(() => { saving = result.current.handleSaveQuota(); void result.current.handleSaveQuota(); });
    expect(api.save).toHaveBeenCalledTimes(1);
    rerender({ selected: tenant('B') }); await ready(result);
    await act(async () => { write.resolve(quota(9 * GB)); await saving; });
    expect(result.current.realQuota?.tenantId).toBe('B'); expect(result.current.quotaValue).toBe(10);
    expect(result.current.quotaSuccessMessage).toBeNull();
  });
});
