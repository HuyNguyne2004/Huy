import React, { useState, useEffect } from 'react';
import { X, HardDrive, AlertCircle, Loader2, Check, Layers, ArrowUpRight, ArrowDownLeft, Server } from 'lucide-react';
import { Department } from '@/features/tenants/types';
import { useTenantAdminContext } from '@/features/tenants/context/TenantAdminContext';
import { QuotaUnitInput } from '@/components/common';
import {
  QuotaUnit,
  UNIT_BYTES,
  unitToBytes,
  bytesToUnit,
  formatQuotaAuto,
} from '@/utils/quotaUnitUtils';
import { DepartmentQuotaByProviderPanel } from './DepartmentQuotaByProviderPanel';
import { getDepartmentQuotaAllocationsApi, type DepartmentQuotaAllocationsDto } from '../api/tenantQueries';

type TabId = 'fifo' | 'by-provider';

interface AllocateDepartmentQuotaModalProps {
  isOpen: boolean;
  onClose: () => void;
  department: Department | null;
}

export const AllocateDepartmentQuotaModal: React.FC<AllocateDepartmentQuotaModalProps> = ({
  isOpen,
  onClose,
  department,
}) => {
  const { tenant, handleAllocateDepartmentQuota } = useTenantAdminContext();
  const [activeTab, setActiveTab] = useState<TabId>('fifo');
  const [quotaValue, setQuotaValue] = useState<number>(50);
  const [quotaUnit, setQuotaUnit] = useState<QuotaUnit>('GB');
  const [selectedStorageProviderId, setSelectedStorageProviderId] = useState<string>('');
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [limits, setLimits] = useState<{ key: string; data: DepartmentQuotaAllocationsDto } | null>(null);
  const [limitsError, setLimitsError] = useState(false);
  const [limitsReload, setLimitsReload] = useState(0);

  useEffect(() => {
    let active = true;
    setLimits(null); setLimitsError(false);
    if (!isOpen || !department) return;
    const key = `${tenant.id}:${department.id}`;
    void getDepartmentQuotaAllocationsApi(tenant.id, department.id).then(data => {
      if (!active) return;
      if (data) setLimits({ key, data }); else setLimitsError(true);
    }).catch(() => { if (active) setLimitsError(true); });
    return () => { active = false; };
  }, [isOpen, department?.id, tenant.id, limitsReload]);

  useEffect(() => {
    if (department) {
      setQuotaValue(department.allocatedStorageGB || 50);
      setQuotaUnit('GB');
      setErrorMsg(null);
      setActiveTab('fifo');
    }
  }, [department]);

  // Quota còn trống (chưa phân bổ cho các phòng ban) của Tenant
  const unallocatedBytes = tenant.unallocatedBytes !== undefined
    ? tenant.unallocatedBytes
    : (tenant.availableBytes !== undefined
      ? tenant.availableBytes
      : Math.max(0, (tenant.storageQuotaBytes || 0) - (tenant.allocatedToDepartmentsBytes || 0)));

  useEffect(() => {
    if (!isOpen || !department) return;

    setSelectedStorageProviderId('');
    setErrorMsg(null);

    const deptBytes = department.storageQuotaBytes !== undefined && department.storageQuotaBytes > 0
      ? department.storageQuotaBytes
      : Math.round((department.allocatedStorageGB || 0) * UNIT_BYTES.GB);

    if (deptBytes > 0) {
      if (deptBytes >= UNIT_BYTES.TB) {
        setQuotaUnit('TB');
        setQuotaValue(bytesToUnit(deptBytes, 'TB', 2));
      } else if (deptBytes >= UNIT_BYTES.GB) {
        setQuotaUnit('GB');
        setQuotaValue(bytesToUnit(deptBytes, 'GB', 2));
      } else {
        const exactMb = deptBytes / UNIT_BYTES.MB;
        setQuotaUnit('MB');
        setQuotaValue(bytesToUnit(deptBytes, 'MB', Number.isInteger(exactMb) ? 0 : 1));
      }
    } else if (unallocatedBytes >= 50 * UNIT_BYTES.GB || unallocatedBytes === 0) {
      setQuotaUnit('GB');
      setQuotaValue(50);
    } else if (unallocatedBytes >= UNIT_BYTES.GB) {
      setQuotaUnit('GB');
      setQuotaValue(Math.min(10, Math.floor(unallocatedBytes / UNIT_BYTES.GB)) || bytesToUnit(unallocatedBytes, 'GB', 1));
    } else {
      setQuotaUnit('MB');
      setQuotaValue(bytesToUnit(unallocatedBytes, 'MB', 0));
    }
  }, [isOpen, department, unallocatedBytes]);

  if (!isOpen || !department) return null;

  const tenantAllocations = tenant.allocations ?? [];
  const deptAllocations = department.allocations ?? [];

  const currentDeptBytes = department.storageQuotaBytes !== undefined && department.storageQuotaBytes > 0
    ? department.storageQuotaBytes
    : Math.round((department.allocatedStorageGB || 0) * UNIT_BYTES.GB);
  const usedDeptBytes = department.storageUsedBytes || 0;
  const currentLimits = limits?.key === `${tenant.id}:${department.id}` ? limits.data : null;
  const localFloor = deptAllocations.reduce((sum, row) => sum + Math.max(row.usedBytes, row.allocatedToChildrenBytes), 0);
  const minimumTotal = Math.max(usedDeptBytes, localFloor, currentLimits?.minimumTotalQuotaBytes
    ?? currentLimits?.items.reduce((sum, row) => sum + row.minTargetBytes, 0) ?? 0);

  const chosenTenantAlloc = selectedStorageProviderId
    ? tenantAllocations.find((a) => a.storageProviderId === selectedStorageProviderId)
    : undefined;
  const chosenProviderFreeBytes = chosenTenantAlloc
    ? Math.max(0, chosenTenantAlloc.grantedBytes - chosenTenantAlloc.allocatedToChildrenBytes)
    : 0;

  // Tổng quota mà phòng ban đang nắm giữ trên nguồn Drive được chọn (nếu có)
  const deptGrantedOnSelectedProvider = selectedStorageProviderId
    ? deptAllocations
        .filter((a) => a.storageProviderId === selectedStorageProviderId)
        .reduce((sum, a) => sum + (a.grantedBytes || 0), 0)
    : currentDeptBytes;

  // Khi chỉ định nguồn Drive:
  // - Tăng tối đa = hạn mức hiện tại của phòng + phần còn trống của nguồn Drive đó ở cấp Tenant
  // - Hạ tối thiểu = giới hạn bảo vệ nhân viên/Kho chung hiện tại, trên đúng nguồn được chọn.
  const maxPossibleBytes = selectedStorageProviderId
    ? currentDeptBytes + chosenProviderFreeBytes
    : currentDeptBytes + unallocatedBytes;

  const providerReducible = currentLimits?.items.find(row => row.storageProviderId === selectedStorageProviderId)?.reducibleBytes ?? 0;
  const minPossibleBytes = selectedStorageProviderId
    ? Math.max(minimumTotal, currentDeptBytes - providerReducible)
    : minimumTotal;

  const currentQuotaBytes = unitToBytes(quotaValue, quotaUnit);
  const deltaBytes = currentQuotaBytes - currentDeptBytes;
  const isBelowUsed = usedDeptBytes > 0 && currentQuotaBytes < usedDeptBytes;
  const isBelowCommitments = deltaBytes < 0 && currentQuotaBytes < minimumTotal;
  const reductionNeedsLimits = deltaBytes < 0 && !currentLimits;
  const isBelowProviderMin = !!selectedStorageProviderId && !isBelowUsed && !isBelowCommitments
    && !reductionNeedsLimits && currentQuotaBytes < minPossibleBytes;
  const isOverMax = currentQuotaBytes > maxPossibleBytes;

  const selectedSourceLabel = chosenTenantAlloc?.storageProviderName || 'nguồn tự động (FIFO)';

  const presets: Array<{ val: number; unit: QuotaUnit }> = [
    { val: 10, unit: 'GB' },
    { val: 25, unit: 'GB' },
    { val: 50, unit: 'GB' },
    { val: 100, unit: 'GB' },
    { val: 500, unit: 'GB' },
    { val: 1, unit: 'TB' },
  ];

  const handleSelectProvider = (providerId: string) => {
    setSelectedStorageProviderId(providerId);
    setErrorMsg(null);
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (currentQuotaBytes <= 0) {
      setErrorMsg('Hạn mức Quota phải lớn hơn 0.');
      return;
    }

    if (usedDeptBytes > 0 && currentQuotaBytes < usedDeptBytes) {
      setErrorMsg(`Không thể hạ Quota thấp hơn dung lượng phòng ban đã sử dụng (${formatQuotaAuto(usedDeptBytes)}).`);
      return;
    }

    if (reductionNeedsLimits || isBelowCommitments) {
      setErrorMsg(reductionNeedsLimits ? 'Chưa tải được giới hạn thu hồi. Vui lòng tải lại dữ liệu.'
        : `Không thể thu hồi quota đã cấp cho nhân viên hoặc Kho chung. Hạn mức tối thiểu: ${formatQuotaAuto(minimumTotal)}.`);
      return;
    }

    if (isBelowProviderMin && chosenTenantAlloc) {
      setErrorMsg(
        `Phòng ban chỉ đang có ${formatQuotaAuto(deptGrantedOnSelectedProvider)} từ nguồn '${chosenTenantAlloc.storageProviderName}'. Mức tổng tối thiểu khi rút từ nguồn này là ${formatQuotaAuto(minPossibleBytes)}.`
      );
      return;
    }

    if (currentQuotaBytes > maxPossibleBytes) {
      setErrorMsg(
        selectedStorageProviderId && chosenTenantAlloc
          ? `Nguồn '${chosenTenantAlloc.storageProviderName}' chỉ còn ${formatQuotaAuto(chosenProviderFreeBytes)}. Tối đa có thể cấp cho phòng ban là ${formatQuotaAuto(maxPossibleBytes)}.`
          : `Không đủ Quota khả dụng. Tối đa có thể cấp cho phòng ban này là ${formatQuotaAuto(maxPossibleBytes)}.`
      );
      return;
    }

    setIsSubmitting(true);
    setErrorMsg(null);
    try {
      const success = await handleAllocateDepartmentQuota(
        department.id,
        currentQuotaBytes,
        true,
        selectedStorageProviderId || undefined
      );
      if (success) {
        onClose();
      }
    } catch (err: any) {
      setErrorMsg(err?.message || 'Có lỗi xảy ra khi cấp Quota cho phòng ban.');
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-slate-900/40 backdrop-blur-xs animate-in fade-in duration-150">
      <div className="bg-white rounded-2xl max-w-lg w-full border border-slate-200 shadow-2xl overflow-hidden animate-in zoom-in-95 duration-150">
        {/* Header */}
        <div className="px-5 py-4 border-b border-slate-100 flex items-center justify-between bg-slate-50/50">
          <div className="flex items-center gap-2.5">
            <div className="w-8 h-8 rounded-lg bg-blue-100 text-blue-600 flex items-center justify-center">
              <HardDrive className="w-4 h-4" />
            </div>
            <div>
              <h3 className="font-bold text-slate-900 text-sm">Cấp Quota Lưu Trữ Phòng Ban</h3>
              <p className="text-[11px] text-slate-500">{department.name}</p>
            </div>
          </div>
          <button
            type="button"
            onClick={onClose}
            disabled={isSubmitting}
            className="text-slate-400 hover:text-slate-600 p-1.5 rounded-lg hover:bg-slate-100 transition-colors cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        {/* Tab switcher */}
        <div className="flex border-b border-slate-100 bg-slate-50/50">
          <button
            type="button"
            onClick={() => setActiveTab('fifo')}
            className={`flex items-center gap-1.5 px-4 py-2.5 text-xs font-semibold transition-colors border-b-2 cursor-pointer ${
              activeTab === 'fifo'
                ? 'border-blue-600 text-blue-700 bg-white'
                : 'border-transparent text-slate-500 hover:text-slate-700 hover:bg-white/60'
            }`}
          >
            <Layers className="w-3.5 h-3.5" />
            Tổng hạn mức (FIFO)
          </button>
          <button
            type="button"
            onClick={() => setActiveTab('by-provider')}
            className={`flex items-center gap-1.5 px-4 py-2.5 text-xs font-semibold transition-colors border-b-2 cursor-pointer ${
              activeTab === 'by-provider'
                ? 'border-blue-600 text-blue-700 bg-white'
                : 'border-transparent text-slate-500 hover:text-slate-700 hover:bg-white/60'
            }`}
          >
            <Server className="w-3.5 h-3.5" />
            Theo nguồn lưu trữ
          </button>
        </div>

        {/* Tab: Theo nguồn lưu trữ */}
        {activeTab === 'by-provider' && (
          <div className="p-5">
            <DepartmentQuotaByProviderPanel department={department} onClose={onClose} />
          </div>
        )}

        {/* Form Body — Tab FIFO */}
        {activeTab === 'fifo' && (
        <form onSubmit={handleSubmit} className="p-5 space-y-4">
          {errorMsg && (
            <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 flex items-start gap-2 text-rose-700 text-xs">
              <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
              <span>{errorMsg}</span>
            </div>
          )}

          {/* Current & Tenant Info */}
          <div className="p-3.5 rounded-xl bg-slate-50 border border-slate-200/80 space-y-2">
            <div className="flex items-center justify-between text-xs">
              <span className="text-slate-500">Hạn mức hiện tại:</span>
              <span className="font-semibold text-slate-900">{formatQuotaAuto(currentDeptBytes)}</span>
            </div>
            {usedDeptBytes > 0 && (
              <div className="flex items-center justify-between text-xs">
                <span className="text-slate-500">Dung lượng đã sử dụng:</span>
                <span className="font-semibold text-blue-700 font-mono">{formatQuotaAuto(usedDeptBytes)}</span>
              </div>
            )}
            <div className="flex items-center justify-between text-xs">
              <span className="text-slate-500">Quota chưa phân bổ (Unallocated):</span>
              <span className="font-semibold text-emerald-600">{formatQuotaAuto(unallocatedBytes)}</span>
            </div>
            <div className="flex items-center justify-between text-xs">
              <span className="text-slate-500">Trưởng phòng phụ trách:</span>
              <span className="font-medium text-slate-700">{department.lead}</span>
            </div>

            {/* Multi-Drive Selector List */}
            {tenantAllocations.length > 0 && (
              <div className="pt-2 border-t border-slate-200/80 space-y-1.5">
                <div className="flex items-center justify-between text-[11px] text-slate-500 font-medium">
                  <span className="flex items-center gap-1 font-semibold text-slate-700">
                    <Layers className="w-3.5 h-3.5 text-blue-600" />
                    <span>Nguồn Drive khả dụng ({tenantAllocations.length}):</span>
                  </span>
                  {selectedStorageProviderId ? (
                    <button
                      type="button"
                      onClick={() => handleSelectProvider('')}
                      className="text-[10px] font-semibold text-blue-600 hover:text-blue-700 hover:underline cursor-pointer"
                    >
                      Đổi về Tự động (FIFO)
                    </button>
                  ) : (
                    <span className="text-[10px] text-slate-400">Nhấn vào Drive để chỉ định</span>
                  )}
                </div>
                <div className="space-y-1.5 max-h-36 overflow-y-auto pr-0.5">
                  {tenantAllocations.map((alloc) => {
                    const freeBytes = Math.max(0, alloc.grantedBytes - alloc.allocatedToChildrenBytes);
                    const isSelected = selectedStorageProviderId === alloc.storageProviderId;
                    const deptOnThisDrive = deptAllocations
                      .filter((d) => d.storageProviderId === alloc.storageProviderId)
                      .reduce((sum, d) => sum + (d.grantedBytes || 0), 0);

                    return (
                      <button
                        type="button"
                        key={alloc.allocationId}
                        onClick={() => handleSelectProvider(isSelected ? '' : alloc.storageProviderId)}
                        disabled={isSubmitting}
                        className={`w-full flex items-center justify-between text-[11px] px-2.5 py-2 rounded-lg border transition-all cursor-pointer text-left ${
                          isSelected
                            ? 'bg-blue-50/90 border-blue-400 ring-1 ring-blue-400/30 shadow-2xs'
                            : 'bg-white border-slate-200/80 hover:border-blue-300 hover:bg-slate-50/70'
                        }`}
                      >
                        <div className="flex items-center gap-2 min-w-0 mr-2">
                          <span
                            className={`font-sans truncate font-medium ${
                              isSelected ? 'text-blue-900 font-semibold' : 'text-slate-700'
                            }`}
                            title={alloc.storageProviderName}
                          >
                            {alloc.storageProviderName}
                          </span>
                          {deptOnThisDrive > 0 && (
                            <span className="text-[10px] px-1.5 py-0.5 rounded bg-slate-100 text-slate-600 font-mono shrink-0">
                              Phòng có: {formatQuotaAuto(deptOnThisDrive)}
                            </span>
                          )}
                        </div>
                        <div className="flex items-center gap-1.5 shrink-0">
                          <span className="text-emerald-700 font-semibold font-mono">
                            còn {formatQuotaAuto(freeBytes)}
                          </span>
                          {isSelected && (
                            <span className="text-[10px] bg-blue-600 text-white px-1.5 py-0.5 rounded font-semibold">
                              Đã chọn
                            </span>
                          )}
                        </div>
                      </button>
                    );
                  })}
                </div>
              </div>
            )}
          </div>

          {/* Storage Provider Dropdown */}
          {tenantAllocations.length > 0 && (
            <div>
              <label
                htmlFor="dept-quota-storage-provider"
                className="block text-[11px] font-bold text-slate-700 mb-1.5"
              >
                Chỉ định Nguồn Lưu Trữ (Drive Provider)
              </label>
              <select
                id="dept-quota-storage-provider"
                value={selectedStorageProviderId}
                onChange={(e) => handleSelectProvider(e.target.value)}
                disabled={isSubmitting}
                className="w-full text-xs border border-slate-200 rounded-lg px-3 py-2 bg-white hover:bg-slate-50 text-slate-900 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500 transition-all cursor-pointer font-medium"
              >
                <option value="">⚡ Tự động phân bổ (FIFO / LIFO - Theo chính sách hệ thống)</option>
                {tenantAllocations.map((alloc) => {
                  const freeBytes = Math.max(0, alloc.grantedBytes - alloc.allocatedToChildrenBytes);
                  return (
                    <option key={alloc.storageProviderId} value={alloc.storageProviderId}>
                      ☁️ {alloc.storageProviderName} (Còn trống: {formatQuotaAuto(freeBytes)})
                    </option>
                  );
                })}
              </select>
            </div>
          )}

          {/* Input Quota with Unit */}
          <div>
            <QuotaUnitInput
              value={quotaValue}
              unit={quotaUnit}
              onChange={(val, u) => {
                setQuotaValue(val);
                setQuotaUnit(u);
                setErrorMsg(null);
              }}
              maxBytes={maxPossibleBytes}
              minBytes={minPossibleBytes}
              helperText={`Tối thiểu ${formatQuotaAuto(minPossibleBytes)}. Không thu hồi phần đã cấp cho nhân viên/Kho chung hoặc đang dùng.`}
              label="Hạn mức Quota mới"
              required
            />
          </div>

          {/* Delta summary hint */}
          {currentQuotaBytes > 0 && deltaBytes !== 0 && !isBelowUsed && !isBelowCommitments && !reductionNeedsLimits && !isBelowProviderMin && !isOverMax && (
            <div
              className={`px-3 py-2 rounded-lg border text-[11px] font-medium flex items-center gap-1.5 ${
                deltaBytes > 0
                  ? 'bg-emerald-50/70 border-emerald-200 text-emerald-800'
                  : 'bg-amber-50/70 border-amber-200 text-amber-800'
              }`}
            >
              {deltaBytes > 0 ? (
                <>
                  <ArrowUpRight className="w-3.5 h-3.5 shrink-0 text-emerald-600" />
                  <span>
                    Sẽ cấp thêm <strong>+{formatQuotaAuto(deltaBytes)}</strong> từ{' '}
                    <strong>{selectedSourceLabel}</strong>.
                  </span>
                </>
              ) : (
                <>
                  <ArrowDownLeft className="w-3.5 h-3.5 shrink-0 text-amber-600" />
                  <span>
                    Sẽ thu hồi <strong>-{formatQuotaAuto(-deltaBytes)}</strong> trả về{' '}
                    <strong>
                      {selectedStorageProviderId ? chosenTenantAlloc?.storageProviderName : 'nguồn Tenant (LIFO)'}
                    </strong>
                    .
                  </span>
                </>
              )}
            </div>
          )}

          {/* Cảnh báo không thể hạ thấp hơn dung lượng đã dùng */}
          {isBelowUsed && (
            <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 flex items-start gap-2 text-rose-700 text-xs">
              <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
              <span>Không thể hạ Quota thấp hơn dung lượng phòng ban đã sử dụng ({formatQuotaAuto(usedDeptBytes)}).</span>
            </div>
          )}

          {isBelowCommitments && <p role="alert" className="text-xs text-rose-700">
            Không thể thu hồi quota đã cấp cho nhân viên hoặc Kho chung. Hạn mức tối thiểu: {formatQuotaAuto(minimumTotal)}.
          </p>}
          {reductionNeedsLimits && <p role="status" className="text-xs text-slate-600">
            {limitsError ? 'Không tải được giới hạn thu hồi.' : 'Đang tải giới hạn thu hồi...'}
            {limitsError && <button type="button" className="ml-2 text-blue-600" onClick={() => setLimitsReload(v => v + 1)}>Thử lại</button>}
          </p>}
          {/* Cảnh báo không đủ quota trên Drive được chọn để giảm */}
          {isBelowProviderMin && chosenTenantAlloc && (
            <div className="p-3 rounded-lg bg-amber-50 border border-amber-200 flex items-start gap-2 text-amber-800 text-xs">
              <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
              <span>
                Phòng ban chỉ đang có <strong>{formatQuotaAuto(deptGrantedOnSelectedProvider)}</strong> trên nguồn{' '}
                <strong>{chosenTenantAlloc.storageProviderName}</strong>. Mức tổng tối thiểu khi rút từ nguồn này là{' '}
                <strong>{formatQuotaAuto(minPossibleBytes)}</strong>.
              </span>
            </div>
          )}

          {/* Preset Buttons */}
          <div>
            <span className="text-[11px] font-medium text-slate-500 block mb-1.5">Chọn nhanh hạn mức:</span>
            <div className="flex flex-wrap gap-1.5">
              {presets.map((preset) => {
                const isSelected = quotaValue === preset.val && quotaUnit === preset.unit;
                return (
                  <button
                    type="button"
                    key={`${preset.val}-${preset.unit}`}
                    onClick={() => {
                      setQuotaValue(preset.val);
                      setQuotaUnit(preset.unit);
                      setErrorMsg(null);
                    }}
                    className={`text-xs px-2.5 py-1 rounded-md border font-medium transition-colors cursor-pointer ${
                      isSelected
                        ? 'bg-blue-600 text-white border-blue-600'
                        : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-50'
                    }`}
                  >
                    {preset.val} {preset.unit}
                  </button>
                );
              })}
            </div>
          </div>

          {/* Footer Actions */}
          <div className="pt-3 border-t border-slate-100 flex items-center justify-end gap-2">
            <button
              type="button"
              onClick={onClose}
              disabled={isSubmitting}
              className="px-3.5 py-2 text-xs font-semibold text-slate-600 hover:text-slate-800 rounded-lg border border-slate-200 hover:bg-slate-50 transition-colors cursor-pointer"
            >
              Hủy
            </button>
            <button
              type="submit"
              disabled={isSubmitting || isBelowUsed || isBelowCommitments || reductionNeedsLimits || isBelowProviderMin || isOverMax || currentQuotaBytes <= 0}
              className="px-4 py-2 text-xs font-semibold text-white bg-blue-600 hover:bg-blue-700 disabled:opacity-50 rounded-lg flex items-center gap-1.5 shadow-2xs transition-colors cursor-pointer"
            >
              {isSubmitting ? (
                <>
                  <Loader2 className="w-3.5 h-3.5 animate-spin" />
                  <span>Đang cập nhật...</span>
                </>
              ) : (
                <>
                  <Check className="w-3.5 h-3.5" />
                  <span>Xác nhận cấp Quota</span>
                </>
              )}
            </button>
          </div>
        </form>
        )}
      </div>
    </div>
  );
};
export default AllocateDepartmentQuotaModal;
