import React, { useState } from 'react';
import { ArrowLeft, UserPlus, Shield, Check, Info, Loader2, HardDrive, CheckSquare, Square, Trash2 } from 'lucide-react';
import { useTenantAdminContext } from '@/features/tenants/context/TenantAdminContext';
import { TenantUser } from '@/features/tenants/types';
import { QuotaUnitInput } from '@/components/common';
import { QuotaUnit, unitToBytes, formatQuotaAuto } from '@/utils/quotaUnitUtils';

interface CreateDepartmentUserViewProps {
  onBack: () => void;
  onUserCreated?: (newUser: TenantUser) => void;
}

export const CreateDepartmentUserView: React.FC<CreateDepartmentUserViewProps> = ({
  onBack,
}) => {
  const { tenant, handleCreateDepartmentAdmin } = useTenantAdminContext();

  interface ProviderAllocation {
    providerId: string;
    quotaValue: number;
    quotaUnit: QuotaUnit;
  }

  const [allocations, setAllocations] = useState<ProviderAllocation[]>([]);
  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [email, setEmail] = useState('');
  const [phoneNumber, setPhoneNumber] = useState('');
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const toggleProvider = (providerId: string) => {
    setAllocations((prev) => {
      const exists = prev.find((a) => a.providerId === providerId);
      if (exists) return prev.filter((a) => a.providerId !== providerId);
      return [...prev, { providerId, quotaValue: 10, quotaUnit: 'GB' }];
    });
  };

  const updateAllocation = (providerId: string, quotaValue: number, quotaUnit: QuotaUnit) => {
    setAllocations((prev) =>
      prev.map((a) => a.providerId === providerId ? { ...a, quotaValue, quotaUnit } : a)
    );
  };

  const overQuotaProviders = allocations.filter((a) => {
    const alloc = tenant.allocations?.find((ta) => ta.storageProviderId === a.providerId);
    if (!alloc) return false;
    const freeBytes = Math.max(0, alloc.grantedBytes - alloc.allocatedToChildrenBytes);
    return unitToBytes(a.quotaValue, a.quotaUnit) > freeBytes;
  });

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setErrorMessage(null);

    if (!firstName.trim()) { setErrorMessage('Vui lòng nhập họ.'); return; }
    if (!lastName.trim()) { setErrorMessage('Vui lòng nhập tên đệm và tên.'); return; }
    if (!email.trim()) { setErrorMessage('Vui lòng nhập địa chỉ email.'); return; }

    if (overQuotaProviders.length > 0) {
      const names = overQuotaProviders.map((a) => {
        const alloc = tenant.allocations?.find((ta) => ta.storageProviderId === a.providerId);
        return alloc?.storageProviderName || a.providerId;
      });
      setErrorMessage(`Hạn mức vượt dung lượng khả dụng tại: ${names.join(', ')}.`);
      return;
    }

    const [primary, ...additional] = allocations;

    setIsSubmitting(true);
    try {
      const success = await handleCreateDepartmentAdmin({
        email: email.trim(),
        firstName: firstName.trim(),
        lastName: lastName.trim(),
        phoneNumber: phoneNumber.trim() || undefined,
        storageProviderId: primary?.providerId || undefined,
        storageQuotaBytes: primary ? unitToBytes(primary.quotaValue, primary.quotaUnit) || undefined : undefined,
        additionalAllocations: additional.length > 0
          ? additional.map((a) => ({ storageProviderId: a.providerId, quotaBytes: unitToBytes(a.quotaValue, a.quotaUnit) }))
          : undefined,
      });

      if (!success) setIsSubmitting(false);
    } catch (err: any) {
      setErrorMessage(err.message || 'Đã có lỗi xảy ra khi tạo tài khoản.');
      setIsSubmitting(false);
    }
  };

  return (
    <div className="mt-5 space-y-5 animate-in fade-in duration-200">
      {/* Breadcrumb & Navigation */}
      <div className="flex items-center gap-2 text-xs">
        <button
          onClick={onBack}
          className="text-blue-600 hover:text-blue-700 hover:underline font-medium flex items-center gap-1 cursor-pointer"
        >
          <ArrowLeft className="w-3.5 h-3.5" />
          <span>Quay lại</span>
        </button>
        <span className="text-slate-400">/</span>
        <span className="text-slate-600 font-medium">Tạo tài khoản Department Administrator</span>
      </div>

      {errorMessage && (
        <div className="p-3.5 rounded-xl bg-rose-50 border border-rose-200 text-xs text-rose-700 flex items-center gap-2">
          <Info className="w-4 h-4 text-rose-600 shrink-0" />
          <span>{errorMessage}</span>
        </div>
      )}

      <div className="bg-white rounded-xl border border-slate-200/80 shadow-2xs overflow-hidden">
        {/* Header */}
        <div className="p-5 border-b border-slate-100 flex items-center justify-between">
          <div className="flex items-center gap-3">
            <div className="w-10 h-10 rounded-xl bg-blue-50 text-blue-600 flex items-center justify-center">
              <UserPlus className="w-5 h-5" />
            </div>
            <div>
              <h3 className="text-base font-bold text-slate-900 tracking-tight">
                Tạo tài khoản Department Administrator
              </h3>
            </div>
          </div>

          <button
            type="button"
            onClick={onBack}
            className="text-xs font-semibold px-3.5 py-1.5 rounded-lg border border-slate-200 hover:bg-slate-50 text-slate-700 transition-colors cursor-pointer"
          >
            Hủy
          </button>
        </div>

        {/* Form Body */}
        <form onSubmit={handleSubmit} className="p-6 space-y-6">
          <div className="grid grid-cols-1 md:grid-cols-2 gap-6">
            {/* Department Role Badge (Fixed as Department Admin) */}
            <div>
              <label className="block text-xs font-bold text-slate-700 mb-1.5">
                Cấp độ quyền hạn tài khoản
              </label>
              <div className="flex items-center gap-2 px-3.5 py-2.5 bg-blue-50/60 border border-blue-200 rounded-lg text-blue-800 text-xs font-semibold">
                <Shield className="w-4 h-4 text-blue-600 shrink-0" />
                <span>Department Administrator (Quản trị viên phòng ban)</span>
              </div>
            </div>

            {/* Family name */}
            <div>
              <label className="block text-xs font-bold text-slate-700 mb-1.5">
                Họ <span className="text-rose-500">*</span>
              </label>
              <input
                type="text"
                required
                value={firstName}
                onChange={(e) => setFirstName(e.target.value)}
                placeholder="Nguyễn"
                className="w-full text-xs border border-slate-200 rounded-lg px-3 py-2.5 text-slate-900 placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500 transition-all"
              />
            </div>

            {/* Middle and given names */}
            <div>
              <label className="block text-xs font-bold text-slate-700 mb-1.5">
                Tên đệm và tên <span className="text-rose-500">*</span>
              </label>
              <input
                type="text"
                required
                value={lastName}
                onChange={(e) => setLastName(e.target.value)}
                placeholder="Văn An"
                className="w-full text-xs border border-slate-200 rounded-lg px-3 py-2.5 text-slate-900 placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500 transition-all"
              />
            </div>

            {/* Email Address */}
            <div>
              <label className="block text-xs font-bold text-slate-700 mb-1.5">
                Email doanh nghiệp <span className="text-rose-500">*</span>
              </label>
              <input
                type="email"
                required
                value={email}
                onChange={(e) => setEmail(e.target.value)}
                placeholder="Nhập email doanh nghiệp..."
                className="w-full text-xs font-mono border border-slate-200 rounded-lg px-3 py-2.5 text-slate-900 placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500 transition-all"
              />
            </div>

            {/* Phone Number */}
            <div>
              <label className="block text-xs font-bold text-slate-700 mb-1.5">
                Số điện thoại liên hệ <span className="text-slate-400 font-normal">(Tuỳ chọn)</span>
              </label>
              <input
                type="tel"
                value={phoneNumber}
                onChange={(e) => setPhoneNumber(e.target.value)}
                placeholder="Nhập số điện thoại..."
                className="w-full text-xs border border-slate-200 rounded-lg px-3 py-2.5 text-slate-900 placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500 transition-all"
              />
            </div>


            {/* Storage Quota & Provider Source */}
            <div className="space-y-3 md:col-span-2 p-4 rounded-xl bg-slate-50/80 border border-slate-200/80">
              <div className="flex items-center gap-2.5">
                <div className="w-8 h-8 rounded-lg bg-blue-100 text-blue-600 flex items-center justify-center shrink-0">
                  <HardDrive className="w-4 h-4" />
                </div>
                <div>
                  <p className="text-xs font-bold text-slate-800">Kho Lưu Trữ & Hạn mức Quota</p>
                  <p className="text-[11px] text-slate-500 mt-0.5">Chọn một hoặc nhiều kho, nhập quota riêng cho từng kho</p>
                </div>
              </div>

              {/* Provider cards */}
              {tenant.allocations && tenant.allocations.length > 0 ? (
                <div className="space-y-2 pt-2 border-t border-slate-200/70">
                  {tenant.allocations.map((alloc) => {
                    const freeBytes = Math.max(0, alloc.grantedBytes - alloc.allocatedToChildrenBytes);
                    const usedBytes = alloc.grantedBytes - freeBytes;
                    const grantedGB = Number((alloc.grantedBytes / (1024 ** 3)).toFixed(1));
                    const isSelected = allocations.some((a) => a.providerId === alloc.storageProviderId);
                    const selectedAlloc = allocations.find((a) => a.providerId === alloc.storageProviderId);
                    const isOver = isSelected && selectedAlloc
                      ? unitToBytes(selectedAlloc.quotaValue, selectedAlloc.quotaUnit) > freeBytes
                      : false;

                    return (
                      <div
                        key={alloc.allocationId}
                        className={`rounded-xl border transition-all ${
                          isSelected
                            ? isOver
                              ? 'bg-rose-50/60 border-rose-300 ring-1 ring-rose-300/40'
                              : 'bg-blue-50/60 border-blue-300 ring-1 ring-blue-300/40'
                            : 'bg-white border-slate-200 hover:border-slate-300'
                        }`}
                      >
                        {/* Card header — click to toggle */}
                        <div
                          className="flex items-center gap-3 p-3 cursor-pointer select-none"
                          onClick={() => toggleProvider(alloc.storageProviderId)}
                        >
                          <span className={`shrink-0 ${isSelected ? 'text-blue-600' : 'text-slate-400'}`}>
                            {isSelected ? <CheckSquare className="w-4 h-4" /> : <Square className="w-4 h-4" />}
                          </span>

                          <div className="flex-1 min-w-0">
                            <div className="flex items-center gap-2 flex-wrap">
                              <span className="text-xs font-bold text-slate-800 truncate">{alloc.storageProviderName}</span>
                              <span className="text-[10px] px-1.5 py-0.5 rounded font-semibold bg-slate-100 text-slate-500">
                                {alloc.storageProviderType === 1 ? 'Google Drive' : alloc.storageProviderType === 2 ? 'OneDrive' : 'Local'}
                              </span>
                            </div>
                            <div className="flex items-center gap-3 mt-1">
                              <span className="text-[11px] text-slate-500">
                                Có thể cấp: <span className="font-bold text-emerald-600 font-mono">{formatQuotaAuto(freeBytes)}</span>
                              </span>
                              <div className="flex-1 bg-slate-100 rounded-full h-1 overflow-hidden">
                                <div
                                  className="bg-blue-500 h-1 rounded-full"
                                  style={{ width: `${Math.min(100, Math.round((usedBytes / (alloc.grantedBytes || 1)) * 100))}%` }}
                                />
                              </div>
                              <span className="text-[10px] text-slate-400 shrink-0">Tổng {grantedGB} GB</span>
                            </div>
                          </div>

                          {isSelected && (
                            <button
                              type="button"
                              onClick={(e) => { e.stopPropagation(); toggleProvider(alloc.storageProviderId); }}
                              className="shrink-0 text-slate-400 hover:text-rose-500 transition-colors"
                            >
                              <Trash2 className="w-3.5 h-3.5" />
                            </button>
                          )}
                        </div>

                        {/* Inline quota input when selected */}
                        {isSelected && selectedAlloc && (
                          <div className="px-3 pb-3 pt-0">
                            <div className="border-t border-slate-200/70 pt-3">
                              <QuotaUnitInput
                                value={selectedAlloc.quotaValue}
                                unit={selectedAlloc.quotaUnit}
                                onChange={(val, u) => updateAllocation(alloc.storageProviderId, val, u)}
                                maxBytes={freeBytes}
                                label="Dung lượng cấp phát từ kho này"
                              />
                              {isOver && (
                                <p className="text-[11px] text-rose-600 mt-1.5 font-medium">
                                  Vượt dung lượng khả dụng ({formatQuotaAuto(freeBytes)})
                                </p>
                              )}
                            </div>
                          </div>
                        )}
                      </div>
                    );
                  })}
                </div>
              ) : (
                <p className="text-xs text-slate-500 italic pt-2 border-t border-slate-200/70">
                  Tổ chức chưa được cấp kho lưu trữ nào. Liên hệ Quản trị hệ thống để cấp thêm.
                </p>
              )}

              {/* Summary of selected allocations */}
              {allocations.length > 0 && (
                <div className="p-3 rounded-lg bg-blue-50 border border-blue-200/80 space-y-1 mt-1">
                  <p className="text-[11px] font-bold text-blue-800">Tổng hợp cấp phát ({allocations.length} kho):</p>
                  {allocations.map((a) => {
                    const name = tenant.allocations?.find((ta) => ta.storageProviderId === a.providerId)?.storageProviderName || a.providerId;
                    return (
                      <div key={a.providerId} className="flex justify-between text-[11px] text-blue-700">
                        <span>{name}</span>
                        <span className="font-mono font-bold">{a.quotaValue} {a.quotaUnit}</span>
                      </div>
                    );
                  })}
                </div>
              )}
            </div>
          </div>

          {/* Call to action footer */}
          <div className="pt-3 border-t border-slate-100 flex items-center justify-end gap-3">
            <button
              type="button"
              onClick={onBack}
              disabled={isSubmitting}
              className="px-4 py-2 text-xs font-semibold rounded-lg border border-slate-200 bg-white text-slate-700 hover:bg-slate-50 transition-colors cursor-pointer disabled:opacity-50"
            >
              Hủy bỏ
            </button>

            <button
              type="submit"
              disabled={isSubmitting || overQuotaProviders.length > 0}
              className="px-5 py-2 text-xs font-bold rounded-lg bg-blue-600 hover:bg-blue-700 text-white transition-colors shadow-2xs flex items-center gap-2 cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed"
            >
              {isSubmitting ? (
                <>
                  <Loader2 className="w-4 h-4 animate-spin" />
                  <span>Đang gửi thư mời...</span>
                </>
              ) : (
                <>
                  <Check className="w-4 h-4" />
                  <span>Gửi thư mời Department Admin</span>
                </>
              )}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
};
