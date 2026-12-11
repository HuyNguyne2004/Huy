import { useCallback, useEffect, useRef, useState } from 'react';
import { getTenantStorageQuota, TenantQuotaData } from '@/features/tenants/api';
import { getStorageProvidersApi, getStorageProviderAvailableQuotaApi } from '../api/systemAdminQueries';
import { allocateTenantStorageQuotaApi } from '../api/systemAdminCommands';
import { StorageProviderItem, SystemTenant } from '../types';
import { formatQuotaAuto, QuotaUnit, UNIT_BYTES, unitToBytes } from '@/utils/quotaUnitUtils';
import { minimumTenantQuotaBytes } from './tenantQuotaLimits';

type Availability = { totalCapacityBytes: number; cloudFreeBytes: number; alreadyAllocatedBytes: number; availableToAllocateBytes: number };
const emptyProvider = '00000000-0000-0000-0000-000000000000';
const inputFor = (bytes: number) => {
  const unit: QuotaUnit = bytes >= UNIT_BYTES.TB ? 'TB' : bytes > 0 && bytes < UNIT_BYTES.GB ? 'MB' : 'GB';
  return { value: bytes / UNIT_BYTES[unit], unit };
};
const message = (e: unknown) => e instanceof Error ? e.message : 'Không thể cập nhật quota.';
const validQuota = (q: TenantQuotaData | null | undefined): q is TenantQuotaData => !!q && Number.isSafeInteger(q.storageQuotaBytes) && q.storageQuotaBytes >= 0;

export function useTenantQuotaEditor(tenant: SystemTenant | null, onUpdated?: (id: string, bytes: number) => void | Promise<void>) {
  const tenantId = tenant?.id ?? '';
  const [entry, setEntry] = useState<{ tenantId: string; quota: TenantQuotaData; providers: StorageProviderItem[] } | null>(null);
  const [selection, setSelection] = useState({ tenantId: '', id: '' });
  const [input, setInput] = useState<{ tenantId: string; value: number | null; unit: QuotaUnit }>({ tenantId: '', value: null, unit: 'GB' });
  const [available, setAvailable] = useState<{ tenantId: string; providerId: string; data: Availability } | null>(null);
  const [availabilityError, setAvailabilityError] = useState<string | null>(null);
  const [availabilityLoading, setAvailabilityLoading] = useState(false);
  const [quotaErrorMessage, setQuotaErrorMessage] = useState<string | null>(null);
  const [quotaSuccessMessage, setQuotaSuccessMessage] = useState<string | null>(null);
  const [isSavingQuota, setIsSavingQuota] = useState(false);
  const [needsReload, setNeedsReload] = useState(false);
  const [reload, setReload] = useState(0);
  const live = useRef({ tenantId: '', providerId: '', ready: false });
  const mounted = useRef(true), busy = useRef(false), quotaSequence = useRef(0), availabilitySequence = useRef(0);
  const realQuota = entry?.tenantId === tenantId ? entry.quota : null;
  const providers = entry?.tenantId === tenantId ? entry.providers : [];
  const selectedProviderId = selection.tenantId === tenantId ? selection.id : '';
  const quotaValue = input.tenantId === tenantId ? input.value : null;
  const quotaUnit = input.tenantId === tenantId ? input.unit : 'GB';
  live.current = { tenantId, providerId: selectedProviderId, ready: !!realQuota };
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; quotaSequence.current++; availabilitySequence.current++; }; }, []);

  useEffect(() => {
    const sequence = ++quotaSequence.current;
    setNeedsReload(false); setEntry(null); setAvailable(null); setSelection({ tenantId, id: '' });
    setInput({ tenantId, value: null, unit: 'GB' }); setQuotaErrorMessage(null); setQuotaSuccessMessage(null);
    if (!tenantId) return;
    void Promise.allSettled([getTenantStorageQuota(tenantId), getStorageProvidersApi(true)]).then(([q, p]) => {
      if (!mounted.current || quotaSequence.current !== sequence || live.current.tenantId !== tenantId) return;
      if (q.status !== 'fulfilled' || !validQuota(q.value)) {
        setQuotaErrorMessage('Không thể tải quota hiện tại. Vui lòng tải lại dữ liệu.'); return;
      }
      const list = p.status === 'fulfilled' && Array.isArray(p.value) ? p.value : [];
      const providerId = q.value.storageProviderId || q.value.allocations?.[0]?.storageProviderId || list[0]?.id || '';
      setEntry({ tenantId, quota: q.value, providers: list }); setSelection({ tenantId, id: providerId });
      setInput({ tenantId, ...inputFor(q.value.storageQuotaBytes) });
      if (p.status === 'rejected') setQuotaErrorMessage('Không thể tải danh sách kho lưu trữ. Vui lòng tải lại dữ liệu.');
    });
    return () => { quotaSequence.current++; };
  }, [tenantId, reload]);

  const refreshAvailability = useCallback(async () => {
    const context = { ...live.current }, sequence = ++availabilitySequence.current;
    const current = () => mounted.current && sequence === availabilitySequence.current
      && live.current.tenantId === context.tenantId && live.current.providerId === context.providerId;
    setAvailable(null); setAvailabilityError(null);
    if (!context.tenantId || !context.providerId || !context.ready) { setAvailabilityLoading(false); return false; }
    setAvailabilityLoading(true);
    try {
      const data = await getStorageProviderAvailableQuotaApi(context.providerId);
      if (!data || !['totalCapacityBytes', 'cloudFreeBytes', 'alreadyAllocatedBytes', 'availableToAllocateBytes']
        .every(k => Number.isSafeInteger(data[k]) && data[k] >= 0)) throw new Error('Dữ liệu dung lượng kho lưu trữ không hợp lệ.');
      if (!current()) return false;
      setAvailable({ tenantId: context.tenantId, providerId: context.providerId, data }); return true;
    } catch (e) {
      if (current()) setAvailabilityError('Không thể tải dung lượng khả dụng. ' + message(e));
      return false;
    } finally { if (current()) setAvailabilityLoading(false); }
  }, []);
  useEffect(() => { void refreshAvailability(); return () => { availabilitySequence.current++; }; }, [tenantId, selectedProviderId, !!realQuota, refreshAvailability]);

  const providerAvailable = available?.tenantId === tenantId && available.providerId === selectedProviderId ? available.data : null;
  const quotaBytes = realQuota?.storageQuotaBytes ?? 0;
  const targetQuotaBytes = quotaValue === null ? null : unitToBytes(quotaValue, quotaUnit);
  const validInput = quotaValue !== null && Number.isFinite(quotaValue) && quotaValue >= 0
    && Number.isSafeInteger(targetQuotaBytes) && targetQuotaBytes! >= 0;
  const deltaBytes = targetQuotaBytes === null ? 0 : targetQuotaBytes - quotaBytes;
  const isChanged = validInput && deltaBytes !== 0;
  const isTenantSuspended = realQuota?.isActive === false || tenant?.status === 'Suspended';
  const providerRemainingBytes = providerAvailable?.availableToAllocateBytes ?? 0;
  const maxAllowedBytes = Math.min(Number.MAX_SAFE_INTEGER, quotaBytes + providerRemainingBytes);
  const isAboveMax = deltaBytes > 0 && !!providerAvailable && deltaBytes > providerRemainingBytes;
  const minAllowedBytes = minimumTenantQuotaBytes(realQuota);
  const isBelowMin = deltaBytes < 0 && targetQuotaBytes !== null && targetQuotaBytes < minAllowedBytes;
  const canSave = !!realQuota && validInput && isChanged && !isSavingQuota && !isTenantSuspended
    && !isBelowMin
    && (deltaBytes < 0 || !needsReload && !!selectedProviderId && !!providerAvailable && !availabilityLoading && !isAboveMax);
  const setQuotaValueAndUnit = (value: number | null, unit: QuotaUnit) => {
    setInput({ tenantId, value, unit }); setQuotaErrorMessage(null); setQuotaSuccessMessage(null);
  };
  const handleResetQuota = () => { if (realQuota) { setInput({ tenantId, ...inputFor(quotaBytes) }); setQuotaErrorMessage(null); setQuotaSuccessMessage(null); } };
  const selectProvider = (id: string) => { setSelection({ tenantId, id }); setQuotaErrorMessage(null); setQuotaSuccessMessage(null); };
  const handleSaveQuota = async () => {
    if (busy.current) return;
    if (!canSave || targetQuotaBytes === null) {
      setQuotaErrorMessage(!validInput ? 'Vui lòng nhập quota hợp lệ, không được để trống.'
        : isBelowMin ? `Không thể thu hồi quota đã cấp cho phòng ban hoặc đang dùng. Hạn mức tối thiểu: ${formatQuotaAuto(minAllowedBytes)}. Hãy giảm hạn mức phòng ban trước.`
        : 'Dữ liệu quota chưa sẵn sàng hoặc vượt dung lượng khả dụng.'); return;
    }
    const id = tenantId, target = targetQuotaBytes, generation = quotaSequence.current;
    const providerId = selectedProviderId || realQuota?.storageProviderId || emptyProvider;
    const currentTenant = () => mounted.current && live.current.tenantId === id && quotaSequence.current === generation;
    busy.current = true; setIsSavingQuota(true); setQuotaErrorMessage(null); setQuotaSuccessMessage(null);
    try {
      const written = await allocateTenantStorageQuotaApi(id, { storageProviderId: providerId, quotaBytes: target });
      let refreshed: TenantQuotaData | null = null, refreshFailed = false;
      try { refreshed = await getTenantStorageQuota(id); if (!validQuota(refreshed)) refreshFailed = true; }
      catch { refreshFailed = true; }
      const confirmed = validQuota(refreshed) ? refreshed : validQuota(written) ? written : null;
      if (currentTenant()) {
        if (confirmed) {
          setEntry(previous => previous?.tenantId === id ? { ...previous, quota: confirmed } : previous);
          setInput({ tenantId: id, ...inputFor(confirmed.storageQuotaBytes) });
        } else setEntry(null);
      }
      // Refresh the CURRENT tenant/provider, even if the user switched while this write was pending.
      const availabilityRefreshed = mounted.current ? await refreshAvailability() : false;
      try { await onUpdated?.(id, confirmed?.storageQuotaBytes ?? target); } catch { refreshFailed = true; }
      if (currentTenant()) {
        setNeedsReload(refreshFailed || !availabilityRefreshed);
        setQuotaSuccessMessage('Đã cập nhật hạn mức Quota thành công: ' + formatQuotaAuto(confirmed?.storageQuotaBytes ?? target) + '!');
        if (refreshFailed || !availabilityRefreshed) setQuotaErrorMessage('Quota đã được lưu nhưng chưa thể làm mới đầy đủ dữ liệu. Vui lòng tải lại dữ liệu trước khi cấp thêm.');
      }
    } catch (e) { if (currentTenant()) setQuotaErrorMessage(message(e)); }
    finally { busy.current = false; if (mounted.current) setIsSavingQuota(false); }
  };
  return { realQuota, providers, selectedProviderId, selectProvider, quotaValue, quotaUnit, setQuotaValueAndUnit,
    quotaErrorMessage, quotaSuccessMessage, isSavingQuota, isTenantSuspended, providerAvailable, availabilityError,
    availabilityLoading, quotaLoading: !!tenantId && !realQuota, validInput, targetQuotaBytes, deltaBytes,
    isChanged, isAboveMax, isBelowMin, minAllowedBytes, canSave, maxAllowedBytes, providerRemainingBytes,
    handleResetQuota, handleSaveQuota, refreshAvailability,
    clearQuotaSuccessMessage: () => setQuotaSuccessMessage(null), clearQuotaErrorMessage: () => setQuotaErrorMessage(null), retry: () => setReload(v => v + 1) };
}
