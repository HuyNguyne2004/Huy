import React, { useState, useEffect, useCallback } from 'react';
import { Loader2, AlertCircle, RefreshCw, Server } from 'lucide-react';
import { Department } from '@/features/tenants/types';
import { useTenantAdminContext } from '@/features/tenants/context/TenantAdminContext';
import { getDepartmentQuotaAllocationsApi, DepartmentQuotaAllocationItem } from '@/features/tenants/api/tenantQueries';
import { QuotaUnitInput } from '@/components/common';
import { QuotaUnit, unitToBytes, bytesToUnit, formatQuotaAuto } from '@/utils/quotaUnitUtils';

interface RowState {
  value: number;
  unit: QuotaUnit;
  dirty: boolean;
  error: string | null;
}

interface DepartmentQuotaByProviderPanelProps {
  department: Department;
  onClose: () => void;
}

function pickUnit(bytes: number): QuotaUnit {
  if (bytes >= 1024 ** 4) return 'TB';
  if (bytes >= 1024 ** 3) return 'GB';
  return 'MB';
}

export const DepartmentQuotaByProviderPanel: React.FC<DepartmentQuotaByProviderPanelProps> = ({
  department,
  onClose,
}) => {
  const { tenant, handleAdjustDepartmentQuotaByProvider } = useTenantAdminContext();
  const [loading, setLoading] = useState(true);
  const [fetchError, setFetchError] = useState<string | null>(null);
  const [items, setItems] = useState<DepartmentQuotaAllocationItem[]>([]);
  const [rows, setRows] = useState<Record<string, RowState>>({});
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [submitError, setSubmitError] = useState<string | null>(null);
  const [minimumTotal, setMinimumTotal] = useState(0);

  const loadData = useCallback(async () => {
    setLoading(true);
    setFetchError(null);
    try {
      const dto = await getDepartmentQuotaAllocationsApi(tenant.id, department.id);
      if (!dto) {
        setFetchError('Không tải được dữ liệu hạn mức theo nguồn lưu trữ.');
        return;
      }
      setItems(dto.items);
      setMinimumTotal(dto.minimumTotalQuotaBytes ?? dto.items.reduce((sum, row) => sum + row.minTargetBytes, 0));
      const initRows: Record<string, RowState> = {};
      for (const item of dto.items) {
        const unit = pickUnit(item.grantedBytes);
        initRows[item.storageProviderId] = {
          value: bytesToUnit(item.grantedBytes, unit),
          unit,
          dirty: false,
          error: null,
        };
      }
      setRows(initRows);
    } catch {
      setFetchError('Lỗi khi tải dữ liệu hạn mức theo nguồn lưu trữ.');
    } finally {
      setLoading(false);
    }
  }, [tenant.id, department.id]);

  useEffect(() => {
    loadData();
  }, [loadData]);

  const handleRowChange = (providerId: string, val: number, unit: QuotaUnit) => {
    const item = items.find((i) => i.storageProviderId === providerId);
    if (!item) return;
    const newBytes = unitToBytes(val, unit);
    let error: string | null = null;
    if (newBytes < item.minTargetBytes) {
      error = `Tối thiểu ${formatQuotaAuto(item.minTargetBytes)} (đã cấp cho nhân viên/Kho chung hoặc đang dùng).`;
    } else if (newBytes > item.maxTargetBytes) {
      error = `Tối đa ${formatQuotaAuto(item.maxTargetBytes)} (hạn mức hiện tại + nguồn còn trống).`;
    }
    setRows((prev) => ({
      ...prev,
      [providerId]: { value: val, unit, dirty: newBytes !== item.grantedBytes, error },
    }));
    setSubmitError(null);
  };

  const dirtyItems = items.filter((item) => rows[item.storageProviderId]?.dirty);
  const hasErrors = items.some((item) => rows[item.storageProviderId]?.error);
  const totalCurrentBytes = items.reduce((sum, item) => {
    const row = rows[item.storageProviderId];
    return sum + (row ? unitToBytes(row.value, row.unit) : item.grantedBytes);
  }, 0);
  const isBelowTotalMinimum = totalCurrentBytes < items.reduce((sum, item) => sum + item.grantedBytes, 0)
    && totalCurrentBytes < minimumTotal;

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (dirtyItems.length === 0 || hasErrors || isBelowTotalMinimum) return;
    setIsSubmitting(true);
    setSubmitError(null);
    try {
      const payload = dirtyItems.map((item) => {
        const row = rows[item.storageProviderId];
        return {
          storageProviderId: item.storageProviderId,
          expectedGrantedBytes: item.grantedBytes,
          targetBytes: unitToBytes(row.value, row.unit),
        };
      });
      const success = await handleAdjustDepartmentQuotaByProvider(department.id, payload);
      if (success) {
        onClose();
      }
    } catch (err: any) {
      setSubmitError(err?.message || 'Có lỗi xảy ra khi cập nhật hạn mức.');
    } finally {
      setIsSubmitting(false);
    }
  };

  if (loading) {
    return (
      <div className="flex items-center justify-center py-10 text-slate-400 text-sm gap-2">
        <Loader2 className="w-4 h-4 animate-spin" />
        <span>Đang tải dữ liệu...</span>
      </div>
    );
  }

  if (fetchError) {
    return (
      <div className="p-4 space-y-3">
        <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 flex items-start gap-2 text-rose-700 text-xs">
          <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
          <span>{fetchError}</span>
        </div>
        <button
          type="button"
          onClick={loadData}
          className="flex items-center gap-1.5 text-xs text-blue-600 hover:text-blue-800 font-medium"
        >
          <RefreshCw className="w-3.5 h-3.5" />
          Thử lại
        </button>
      </div>
    );
  }

  if (items.length === 0) {
    return (
      <div className="flex flex-col items-center justify-center py-10 text-slate-400 text-sm gap-2">
        <Server className="w-8 h-8 opacity-40" />
        <span>Phòng ban chưa được cấp hạn mức trên nguồn lưu trữ nào.</span>
      </div>
    );
  }

  return (
    <form onSubmit={handleSubmit} className="space-y-4">
      {isBelowTotalMinimum && <p role="alert" className="text-xs text-rose-700">
        Không thể giảm tổng hạn mức dưới {formatQuotaAuto(minimumTotal)} vì đã cấp cho nhân viên/Kho chung hoặc đang dùng.
      </p>}
      {submitError && (
        <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 flex items-start gap-2 text-rose-700 text-xs">
          <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
          <span>{submitError}</span>
        </div>
      )}

      <div className="space-y-3">
        {items.map((item) => {
          const row = rows[item.storageProviderId];
          if (!row) return null;
          return (
            <div
              key={item.storageProviderId}
              className={`p-3.5 rounded-xl border transition-colors ${
                row.dirty ? 'border-blue-300 bg-blue-50/40' : 'border-slate-200 bg-slate-50'
              }`}
            >
              {/* Provider header */}
              <div className="flex items-center justify-between mb-2.5">
                <div className="flex items-center gap-2">
                  <div className="w-6 h-6 rounded bg-blue-100 text-blue-600 flex items-center justify-center shrink-0">
                    <Server className="w-3.5 h-3.5" />
                  </div>
                  <div>
                    <span className="text-xs font-semibold text-slate-800">{item.storageProviderName}</span>
                    {item.providerType && (
                      <span className="ml-1.5 text-[10px] text-slate-400">{item.providerType}</span>
                    )}
                  </div>
                </div>
                {row.dirty && (
                  <span className="text-[10px] font-semibold text-blue-600 bg-blue-100 px-1.5 py-0.5 rounded">
                    Đã thay đổi
                  </span>
                )}
              </div>

              {/* Stats row */}
              <div className="grid grid-cols-3 gap-1.5 mb-3">
                <div className="text-center">
                  <div className="text-[10px] text-slate-400 mb-0.5">Đã cấp nhân viên</div>
                  <div className="text-xs font-mono font-semibold text-slate-700">
                    {formatQuotaAuto(item.allocatedToChildrenBytes)}
                  </div>
                </div>
                <div className="text-center">
                  <div className="text-[10px] text-slate-400 mb-0.5">Đã sử dụng</div>
                  <div className="text-xs font-mono font-semibold text-blue-700">
                    {formatQuotaAuto(item.usedBytes)}
                  </div>
                </div>
                <div className="text-center">
                  <div className="text-[10px] text-slate-400 mb-0.5">Có thể giảm</div>
                  <div className="text-xs font-mono font-semibold text-emerald-700">
                    {formatQuotaAuto(item.reducibleBytes)}
                  </div>
                </div>
              </div>

              {/* Input */}
              <QuotaUnitInput
                value={row.value}
                unit={row.unit}
                onChange={(val, unit) => handleRowChange(item.storageProviderId, val, unit)}
                minBytes={item.minTargetBytes}
                maxBytes={item.maxTargetBytes}
                label="Hạn mức đích"
                required
              />

              {row.error && (
                <div className="mt-1.5 flex items-start gap-1.5 text-rose-600 text-[11px]">
                  <AlertCircle className="w-3 h-3 shrink-0 mt-0.5" />
                  <span>{row.error}</span>
                </div>
              )}
            </div>
          );
        })}
      </div>

      {/* Total row */}
      <div className="px-3.5 py-2.5 rounded-xl bg-slate-100 border border-slate-200 flex items-center justify-between text-xs">
        <span className="text-slate-500 font-medium">Tổng hạn mức sau điều chỉnh:</span>
        <span className="font-bold text-slate-900 font-mono">{formatQuotaAuto(totalCurrentBytes)}</span>
      </div>

      {/* Footer */}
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
          disabled={isSubmitting || dirtyItems.length === 0 || hasErrors || isBelowTotalMinimum}
          className="px-4 py-2 text-xs font-semibold text-white bg-blue-600 hover:bg-blue-700 disabled:opacity-50 rounded-lg flex items-center gap-1.5 shadow-sm transition-colors cursor-pointer"
        >
          {isSubmitting ? (
            <>
              <Loader2 className="w-3.5 h-3.5 animate-spin" />
              <span>Đang cập nhật...</span>
            </>
          ) : (
            <>
              <span>Lưu thay đổi ({dirtyItems.length})</span>
            </>
          )}
        </button>
      </div>
    </form>
  );
};
