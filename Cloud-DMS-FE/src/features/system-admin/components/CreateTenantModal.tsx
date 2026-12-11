import React, { useState } from 'react';
import {
  X, Building2, Mail, User, ShieldCheck, HardDrive,
  Sparkles, AlertTriangle, CheckSquare, Square, Plus, Trash2,
} from 'lucide-react';
import { CreateSystemTenantPayload, StorageProviderItem } from '../types';
import { QuotaUnitInput } from '@/components/common';
import { QuotaUnit, unitToBytes, formatQuotaAuto } from '@/utils/quotaUnitUtils';

const getAvailableQuotaBytes = (p: StorageProviderItem): number => {
  if (typeof p.availableToGrantBytes === 'number') return Math.max(0, p.availableToGrantBytes);
  if (typeof p.unallocatedCapacityBytes === 'number') return Math.max(0, p.unallocatedCapacityBytes);
  if (p.totalCapacityBytes) {
    return Math.max(0, p.totalCapacityBytes - (p.allocatedToTenantsBytes ?? 0) - (p.externalUsedBytes ?? 0));
  }
  return 0;
};

const formatDisplayQuota = (bytes: number | null | undefined): string => {
  if (!bytes || bytes <= 0) return '0 GB';
  return formatQuotaAuto(bytes, 1);
};

const PROVIDER_TYPE_COLORS: Record<string, string> = {
  googledrive: 'bg-blue-50 text-blue-700 border-blue-200',
  onedrive: 'bg-indigo-50 text-indigo-700 border-indigo-200',
  local: 'bg-slate-100 text-slate-600 border-slate-300',
};

const getTypeColor = (type: string) =>
  PROVIDER_TYPE_COLORS[type?.toLowerCase()] ?? 'bg-slate-100 text-slate-600 border-slate-300';

interface ProviderAllocation {
  providerId: string;
  quotaValue: number;
  quotaUnit: QuotaUnit;
}

interface CreateTenantModalProps {
  isOpen: boolean;
  onClose: () => void;
  onCreate: (payload: CreateSystemTenantPayload) => Promise<void>;
  providers?: StorageProviderItem[];
}

export const CreateTenantModal: React.FC<CreateTenantModalProps> = ({
  isOpen,
  onClose,
  onCreate,
  providers = [],
}) => {
  const [tenantName, setTenantName] = useState('');
  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [email, setEmail] = useState('');
  const [phoneNumber, setPhoneNumber] = useState('');
  const [allocations, setAllocations] = useState<ProviderAllocation[]>([]);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const resetForm = () => {
    setErrorMessage(null);
    setTenantName('');
    setFirstName('');
    setLastName('');
    setEmail('');
    setPhoneNumber('');
    setAllocations([]);
  };

  if (!isOpen) return null;

  const activeProviders = providers.filter(
    (p) => !p.status || p.status.toLowerCase() === 'active' || p.status.toLowerCase() === 'connected'
  );

  const toggleProvider = (providerId: string) => {
    setAllocations((prev) => {
      if (prev.some((a) => a.providerId === providerId)) {
        return prev.filter((a) => a.providerId !== providerId);
      }
      return [...prev, { providerId, quotaValue: 50, quotaUnit: 'GB' }];
    });
  };

  const updateAllocation = (providerId: string, quotaValue: number, quotaUnit: QuotaUnit) => {
    setAllocations((prev) =>
      prev.map((a) => a.providerId === providerId ? { ...a, quotaValue, quotaUnit } : a)
    );
  };

  const overQuotaProviders = allocations.filter((a) => {
    const p = activeProviders.find((p) => p.id === a.providerId);
    if (!p) return false;
    return unitToBytes(a.quotaValue, a.quotaUnit) > getAvailableQuotaBytes(p);
  });

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setErrorMessage(null);

    const missing: string[] = [];
    if (!tenantName.trim()) missing.push('Tên tổ chức');
    if (!firstName.trim()) missing.push('Họ');
    if (!lastName.trim()) missing.push('Tên đệm và tên');
    if (!email.trim()) missing.push('Email');
    if (missing.length > 0) {
      setErrorMessage(`Vui lòng điền: ${missing.join(', ')}.`);
      return;
    }

    if (allocations.length === 0) {
      setErrorMessage('Vui lòng chọn ít nhất một kho lưu trữ và cấp quota cho Tenant.');
      return;
    }

    if (overQuotaProviders.length > 0) {
      const names = overQuotaProviders
        .map((a) => activeProviders.find((p) => p.id === a.providerId)?.name ?? a.providerId)
        .join(', ');
      setErrorMessage(`Hạn mức vượt quá dung lượng có thể cấp tại: ${names}. Vui lòng điều chỉnh lại.`);
      return;
    }

    setIsSubmitting(true);
    try {
      const [primary, ...additional] = allocations;
      const payload: CreateSystemTenantPayload = {
        name: tenantName.trim(),
        adminEmail: email.trim(),
        adminFirstName: firstName.trim(),
        adminLastName: lastName.trim(),
        adminPhoneNumber: phoneNumber.trim() || undefined,
        storageProviderId: primary?.providerId,
        storageQuotaBytes: primary ? unitToBytes(primary.quotaValue, primary.quotaUnit) : undefined,
        storageAllocated: primary ? `${primary.quotaValue} ${primary.quotaUnit}` : undefined,
        additionalAllocations: additional.map((a) => ({
          storageProviderId: a.providerId,
          quotaBytes: unitToBytes(a.quotaValue, a.quotaUnit),
        })),
      };

      await onCreate(payload);
      resetForm();
      onClose();
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-slate-900/50 backdrop-blur-xs animate-in fade-in duration-150">
      <div className="w-full max-w-lg bg-white rounded-2xl shadow-2xl border border-slate-200 overflow-hidden">
        {/* Header */}
        <div className="flex items-center justify-between px-6 py-4 border-b border-slate-100 bg-slate-50/50">
          <div className="flex items-center gap-2.5">
            <div className="p-2 rounded-lg bg-blue-50 text-blue-600">
              <Building2 className="w-4 h-4" />
            </div>
            <div>
              <h3 className="text-base font-bold text-slate-900">
                Khởi tạo Tổ chức & Tenant Admin mới
              </h3>
              <p className="text-xs text-slate-500">
                Tạo Tenant, cấu hình kho lưu trữ và gửi lời mời kích hoạt
              </p>
            </div>
          </div>
          <button
            onClick={onClose}
            className="p-1 rounded-md text-slate-400 hover:text-slate-600 hover:bg-slate-100 transition-colors cursor-pointer"
          >
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Form Body */}
        <form onSubmit={handleSubmit} className="p-6 space-y-4 max-h-[82vh] overflow-y-auto">
          {/* Organization Name */}
          <div>
            <label className="block text-xs font-semibold text-slate-700 mb-1.5">
              Tên Tổ chức (Tenant Name) *
            </label>
            <input
              type="text"
              required
              value={tenantName}
              onChange={(e) => setTenantName(e.target.value)}
              placeholder="Nhập tên tổ chức..."
              className="w-full px-3.5 py-2 text-sm bg-white border border-slate-200 rounded-lg text-slate-900 placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500 transition-all"
            />
          </div>

          {/* Storage Provider & Quota Section */}
          <div className="p-3.5 bg-slate-50/80 border border-slate-200/90 rounded-xl space-y-3">
            <div className="flex items-center justify-between">
              <h4 className="text-xs font-bold text-slate-900 uppercase tracking-wider flex items-center gap-1.5">
                <HardDrive className="w-3.5 h-3.5 text-blue-600" />
                Kho lưu trữ & Dung lượng
                <span className="text-[10px] font-semibold text-rose-500 normal-case tracking-normal">*</span>
              </h4>
              {allocations.length > 0 && (
                <span className="text-[11px] font-semibold text-blue-700 bg-blue-50 border border-blue-200 px-2 py-0.5 rounded-full">
                  {allocations.length} kho đã chọn
                </span>
              )}
            </div>

            {activeProviders.length === 0 ? (
              <p className="text-[11px] text-slate-500 italic py-2 text-center">
                Chưa có Storage Provider nào được kết nối.
              </p>
            ) : (
              <div className="space-y-2">
                {activeProviders.map((p) => {
                  const availableBytes = getAvailableQuotaBytes(p);
                  const allocation = allocations.find((a) => a.providerId === p.id);
                  const isSelected = !!allocation;
                  const isOver = isSelected && unitToBytes(allocation.quotaValue, allocation.quotaUnit) > availableBytes;
                  const usagePercent = p.totalCapacityBytes && p.usedCapacityBytes
                    ? Math.min(100, Math.round((p.usedCapacityBytes / p.totalCapacityBytes) * 100))
                    : null;

                  return (
                    <div
                      key={p.id}
                      className={`rounded-xl border transition-all ${
                        isSelected
                          ? isOver
                            ? 'border-amber-300 bg-amber-50/40'
                            : 'border-blue-300 bg-blue-50/40'
                          : 'border-slate-200 bg-white hover:border-slate-300'
                      }`}
                    >
                      {/* Provider row - clickable to toggle */}
                      <div
                        className="flex items-center gap-2.5 p-3 cursor-pointer select-none"
                        onClick={() => toggleProvider(p.id)}
                      >
                        <div className={`w-4 h-4 rounded flex items-center justify-center shrink-0 transition-colors ${
                          isSelected ? 'text-blue-600' : 'text-slate-300'
                        }`}>
                          {isSelected
                            ? <CheckSquare className="w-4 h-4" />
                            : <Square className="w-4 h-4" />
                          }
                        </div>

                        <div className="flex-1 min-w-0">
                          <div className="flex items-center gap-2 flex-wrap">
                            <span className="text-xs font-semibold text-slate-900 truncate">{p.name}</span>
                            <span className={`text-[10px] px-1.5 py-0.5 rounded-full border font-medium ${getTypeColor(p.type)}`}>
                              {p.type}
                            </span>
                            {p.accountEmail && (
                              <span className="text-[10px] text-slate-400 truncate max-w-[140px]">{p.accountEmail}</span>
                            )}
                          </div>
                          <div className="flex items-center gap-3 mt-1 flex-wrap">
                            <span className="text-[11px] font-semibold text-emerald-600">
                              Có thể cấp: {formatDisplayQuota(availableBytes)}
                            </span>
                            <span className="text-[11px] text-slate-400">
                              Đã dùng: {p.storageUsed || '0 GB'} / {p.capacity || 'N/A'}
                            </span>
                          </div>
                          {usagePercent !== null && (
                            <div className="mt-1.5 h-1 rounded-full bg-slate-200 overflow-hidden w-full max-w-[200px]">
                              <div
                                className={`h-full rounded-full ${
                                  usagePercent > 85 ? 'bg-rose-400' : usagePercent > 60 ? 'bg-amber-400' : 'bg-emerald-400'
                                }`}
                                style={{ width: `${usagePercent}%` }}
                              />
                            </div>
                          )}
                        </div>

                        {isSelected && (
                          <button
                            type="button"
                            onClick={(e) => { e.stopPropagation(); toggleProvider(p.id); }}
                            className="shrink-0 p-1 rounded-md text-slate-300 hover:text-rose-400 hover:bg-rose-50 transition-colors"
                          >
                            <Trash2 className="w-3.5 h-3.5" />
                          </button>
                        )}
                      </div>

                      {/* Quota input - only when selected */}
                      {isSelected && (
                        <div
                          className={`px-3 pb-3 pt-0 border-t ${isOver ? 'border-amber-200' : 'border-blue-100'}`}
                          onClick={(e) => e.stopPropagation()}
                        >
                          <div className="mt-2.5">
                            <QuotaUnitInput
                              value={allocation.quotaValue}
                              unit={allocation.quotaUnit}
                              onChange={(val, u) => updateAllocation(p.id, val, u)}
                              label="Hạn mức cấp cho Tenant"
                              placeholder="50"
                            />
                          </div>
                          {isOver ? (
                            <p className="text-[11px] text-amber-600 mt-1.5 flex items-center gap-1">
                              <AlertTriangle className="w-3 h-3 shrink-0" />
                              Vượt quá dung lượng có thể cấp ({formatDisplayQuota(availableBytes)})
                            </p>
                          ) : (
                            <p className="text-[11px] text-emerald-600 mt-1.5 flex items-center gap-1">
                              <Sparkles className="w-3 h-3 shrink-0" />
                              Sẽ cấp {allocation.quotaValue} {allocation.quotaUnit} từ kho này
                            </p>
                          )}
                        </div>
                      )}
                    </div>
                  );
                })}
              </div>
            )}

            {allocations.length === 0 && activeProviders.length > 0 && (
              <p className="text-[11px] text-rose-500 font-medium flex items-center gap-1">
                <AlertTriangle className="w-3 h-3 shrink-0" />
                Bắt buộc chọn ít nhất một kho lưu trữ và cấp quota trước khi tạo Tenant.
              </p>
            )}

            {allocations.length > 0 && (
              <div className="p-2.5 rounded-lg bg-blue-50 border border-blue-200/80 text-[11px]">
                <div className="font-semibold text-blue-900 mb-1 flex items-center gap-1.5">
                  <Plus className="w-3 h-3" />
                  Tổng quota sẽ cấp cho Tenant:
                </div>
                {allocations.map((a) => {
                  const p = activeProviders.find((p) => p.id === a.providerId);
                  return (
                    <div key={a.providerId} className="flex items-center justify-between text-blue-800 py-0.5">
                      <span className="truncate max-w-[200px]">{p?.name ?? a.providerId}</span>
                      <span className="font-mono font-semibold ml-2 shrink-0">{a.quotaValue} {a.quotaUnit}</span>
                    </div>
                  );
                })}
              </div>
            )}
          </div>

          <div className="border-t border-slate-100 pt-3">
            <div className="flex items-center justify-between mb-3">
              <h4 className="text-xs font-bold text-slate-900 uppercase tracking-wider flex items-center gap-1.5">
                <User className="w-3.5 h-3.5 text-blue-600" />
                Thông tin Quản trị viên đại diện (Tenant Admin)
              </h4>
              <span className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded-full text-[11px] font-semibold bg-indigo-50 text-indigo-700 border border-indigo-200">
                <ShieldCheck className="w-3 h-3 text-indigo-600" />
                Role: Tenant Admin
              </span>
            </div>

            <div className="grid grid-cols-2 gap-3">
              <div>
                <label className="block text-xs font-semibold text-slate-700 mb-1.5">
                  Họ *
                </label>
                <input
                  type="text"
                  required
                  value={firstName}
                  onChange={(e) => setFirstName(e.target.value)}
                  placeholder="Nguyễn"
                  className="w-full px-3.5 py-2 text-sm bg-white border border-slate-200 rounded-lg text-slate-900 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500"
                />
              </div>

              <div>
                <label className="block text-xs font-semibold text-slate-700 mb-1.5">
                  Tên đệm và tên *
                </label>
                <input
                  type="text"
                  required
                  value={lastName}
                  onChange={(e) => setLastName(e.target.value)}
                  placeholder="Văn An"
                  className="w-full px-3.5 py-2 text-sm bg-white border border-slate-200 rounded-lg text-slate-900 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500"
                />
              </div>
            </div>
          </div>

          {/* Email & Phone */}
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="block text-xs font-semibold text-slate-700 mb-1.5">
                Email Quản trị viên *
              </label>
              <input
                type="email"
                required
                value={email}
                onChange={(e) => setEmail(e.target.value)}
                placeholder="Nhập email quản trị viên..."
                className="w-full px-3.5 py-2 text-sm bg-white border border-slate-200 rounded-lg text-slate-900 placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500"
              />
            </div>

            <div>
              <label className="block text-xs font-semibold text-slate-700 mb-1.5">
                Số điện thoại
              </label>
              <input
                type="tel"
                value={phoneNumber}
                onChange={(e) => setPhoneNumber(e.target.value)}
                placeholder="Nhập số điện thoại..."
                className="w-full px-3.5 py-2 text-sm bg-white border border-slate-200 rounded-lg text-slate-900 placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500"
              />
            </div>
          </div>

          {/* Email Invitation Notice */}
          <div className="p-3.5 bg-blue-50/80 border border-blue-200/90 rounded-xl flex items-start gap-3">
            <div className="p-2 bg-blue-100/80 text-blue-700 rounded-lg shrink-0 mt-0.5">
              <Mail className="w-4 h-4" />
            </div>
            <div>
              <h4 className="text-xs font-bold text-blue-950">
                Gửi lời mời & Thiết lập mật khẩu qua Email
              </h4>
              <p className="text-[11px] text-blue-800/80 leading-relaxed mt-0.5">
                Hệ thống sẽ tự động gửi email kích hoạt đến <strong>{email || 'địa chỉ email trên'}</strong> để Tenant Admin tự thiết lập mật khẩu bảo mật và kích hoạt tài khoản.
              </p>
            </div>
          </div>

          {errorMessage && (
            <div
              role="alert"
              className="p-3 rounded-xl bg-rose-50 border border-rose-200 text-rose-700 text-xs font-medium"
            >
              {errorMessage}
            </div>
          )}

          {/* Action buttons */}
          <div className="flex items-center justify-end gap-3 pt-4 border-t border-slate-100">
            <button
              type="button"
              onClick={onClose}
              disabled={isSubmitting}
              className="px-4 py-2 text-xs font-semibold text-slate-600 hover:text-slate-800 hover:bg-slate-100 rounded-full transition-colors cursor-pointer disabled:opacity-50"
            >
              Hủy
            </button>
            <button
              type="submit"
              disabled={isSubmitting || overQuotaProviders.length > 0 || allocations.length === 0}
              className="inline-flex items-center gap-2 px-5 py-2.5 text-xs font-semibold text-white bg-blue-600 hover:bg-blue-700 rounded-full shadow-xs hover:shadow-sm transition-all focus:outline-none focus:ring-2 focus:ring-blue-500/30 cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed"
            >
              <Mail className="w-3.5 h-3.5" />
              <span>{isSubmitting ? 'Đang tạo & Gửi email...' : 'Khởi tạo Tenant & Gửi thư mời'}</span>
            </button>
          </div>
        </form>
      </div>
    </div>
  );
};
