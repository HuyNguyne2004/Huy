import React, { useState, useEffect } from 'react';
import { X, CheckCircle2, XCircle, AlertTriangle, User, Calendar, FileText, HardDrive, Loader2 } from 'lucide-react';
import { quotaApi } from '../api/quotaApi';
import { PendingQuotaRequestDto, QuotaRequestDto } from '../types/quota.types';
import { GB_IN_BYTES, bytesToGB } from '../utils/quotaAvailability';
import { StorageProviderItem } from '../../system-admin/types/systemAdmin.dto';
import { getStorageProvidersApi } from '../../system-admin/api/systemAdminQueries';
import type { TenantQuotaAllocationItem } from '../../tenants/api/tenantQueries';

interface DecideQuotaModalProps {
  isOpen: boolean;
  request: PendingQuotaRequestDto | null;
  onClose: () => void;
  onSuccess: (updated: QuotaRequestDto, message: string) => void;
  onRequestTopUp?: (shortfallBytes: number) => void;
  /** Các pool quota mà tenant đang được cấp — chỉ cần truyền khi người duyệt là TenantAdmin */
  tenantAllocations?: TenantQuotaAllocationItem[];
}

export const DecideQuotaModal: React.FC<DecideQuotaModalProps> = ({
  isOpen,
  request,
  onClose,
  onSuccess,
  onRequestTopUp,
  tenantAllocations,
}) => {
  const [mode, setMode] = useState<'approve' | 'reject'>('approve');
  const [approvalType, setApprovalType] = useState<'full' | 'partial'>('full');
  const [partialGB, setPartialGB] = useState<number>(1);
  const [rejectionReason, setRejectionReason] = useState<string>('');
  const [isLoading, setIsLoading] = useState<boolean>(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [storageProviderId, setStorageProviderId] = useState<string>('');
  const [providers, setProviders] = useState<StorageProviderItem[]>([]);
  const [isLoadingProviders, setIsLoadingProviders] = useState<boolean>(false);

  const bytesToApprove = !request
    ? 0
    : approvalType === 'partial'
      ? Math.round((partialGB || 0) * GB_IN_BYTES)
      : request.requestedAdditionalBytes;
  const remaining = request?.sourceRemainingBytes ?? null;
  const isShort = remaining !== null && bytesToApprove > remaining;
  const showProviderSelector =
    !!request &&
    (request.requesterRole === 'TenantAdmin' ||
      request.requesterRole === 'DepartmentAdmin');

  // TenantAdmin duyệt DeptAdmin → dùng allocations của tenant (có remaining) thay vì system providers
  const useTenantPools =
    !!request &&
    request.requesterRole === 'DepartmentAdmin' &&
    Array.isArray(tenantAllocations) &&
    tenantAllocations.length > 0;

  useEffect(() => {
    if (request) {
      setMode('approve');
      setApprovalType('full');
      const reqGB = Math.max(1, Math.round(request.requestedAdditionalBytes / GB_IN_BYTES));
      setPartialGB(reqGB > 1 ? Math.floor(reqGB / 2) : 1);
      setRejectionReason('');
      setErrorMessage(null);
      setStorageProviderId('');
      setProviders([]);
    }
  }, [request]);

  useEffect(() => {
    if (!showProviderSelector || useTenantPools) return; // tenant pools dùng prop trực tiếp, không fetch
    let cancelled = false;
    setIsLoadingProviders(true);
    getStorageProvidersApi()
      // Chỉ hiện kho lưu trữ đang bật. Chọn một kho đã vô hiệu hoá thì backend ném
      // "Tài khoản lưu trữ không tồn tại hoặc đã bị vô hiệu hoá" (QuotaAllocationService),
      // nên đưa nó vào danh sách chỉ dẫn người duyệt tới một lựa chọn chắc chắn hỏng.
      .then((data) => { if (!cancelled) setProviders(data.filter((p) => p.isActive !== false)); })
      .catch((err) => console.error('Failed to load providers:', err))
      .finally(() => { if (!cancelled) setIsLoadingProviders(false); });
    return () => { cancelled = true; };
  }, [showProviderSelector, useTenantPools, request]);

  if (!isOpen || !request) return null;

  const requestedGB = parseFloat((request.requestedAdditionalBytes / GB_IN_BYTES).toFixed(2));
  const currentGB = typeof request.currentQuotaBytes === 'number' ? parseFloat((request.currentQuotaBytes / GB_IN_BYTES).toFixed(2)) : null;

  const handleApprove = async () => {
    setErrorMessage(null);

    if (approvalType === 'partial') {
      if (!partialGB || partialGB <= 0) {
        setErrorMessage('Dung lượng duyệt phải lớn hơn 0 GB.');
        return;
      }
      if (partialGB > requestedGB) {
        setErrorMessage(`Dung lượng duyệt một phần không được vượt quá mức yêu cầu (${requestedGB} GB).`);
        return;
      }
    }

    if (isShort && !showProviderSelector) {
      setErrorMessage('Nguồn cấp không đủ dung lượng cho mức duyệt này.');
      return;
    }

    if (showProviderSelector && !storageProviderId) {
      setErrorMessage('Vui lòng chọn tài khoản lưu trữ để phân bổ quota.');
      return;
    }

    try {
      setIsLoading(true);
      const payload: { approvedAdditionalBytes: number; storageProviderId?: string } = {
        approvedAdditionalBytes: bytesToApprove,
      };
      if (showProviderSelector && storageProviderId) {
        payload.storageProviderId = storageProviderId;
      }
      const updated = await quotaApi.decideRequest(request.id, payload);
      const isFull = bytesToApprove >= request.requestedAdditionalBytes;
      onSuccess(
        updated,
        isFull
          ? `Đã duyệt đủ +${requestedGB} GB cho ${request.requesterName}.`
          : `Đã duyệt một phần +${partialGB} GB cho ${request.requesterName}.`
      );
      onClose();
    } catch (err: any) {
      console.error('Lỗi khi duyệt quota:', err);
      const msg =
        err?.response?.data?.error ||
        err?.response?.data?.message ||
        err?.message ||
        'Không thể phê duyệt yêu cầu. Vui lòng thử lại sau.';
      setErrorMessage(msg);
    } finally {
      setIsLoading(false);
    }
  };

  const handleReject = async () => {
    setErrorMessage(null);
    if (!rejectionReason.trim()) {
      setErrorMessage('Bắt buộc phải nhập lý do từ chối yêu cầu.');
      return;
    }

    try {
      setIsLoading(true);
      const updated = await quotaApi.rejectRequest(request.id, rejectionReason.trim());
      onSuccess(updated, `Đã từ chối yêu cầu tăng quota của ${request.requesterName}.`);
      onClose();
    } catch (err: any) {
      console.error('Lỗi khi từ chối quota:', err);
      const msg =
        err?.response?.data?.error ||
        err?.response?.data?.message ||
        err?.message ||
        'Không thể từ chối yêu cầu. Vui lòng thử lại sau.';
      setErrorMessage(msg);
    } finally {
      setIsLoading(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-slate-900/50 backdrop-blur-xs">
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby="decide-modal-title"
        className="bg-white rounded-2xl max-w-lg w-full border border-slate-200 shadow-2xl p-6 max-h-[90vh] overflow-y-auto animate-in fade-in zoom-in-95 duration-200"
      >
        {/* Header */}
        <div className="flex items-center justify-between pb-4 border-b border-slate-100">
          <div>
            <h3 id="decide-modal-title" className="font-bold text-slate-900 text-base">
              Xử lý yêu cầu tăng Quota
            </h3>
            <p className="text-xs text-slate-500">
              Yêu cầu từ <span className="font-semibold text-slate-700">{request.requesterName}</span>
              {request.requesterDepartmentName ? ` (${request.requesterDepartmentName})` : ''}
            </p>
          </div>
          <button
            onClick={onClose}
            disabled={isLoading}
            className="p-1.5 text-slate-400 hover:text-slate-600 rounded-full hover:bg-slate-100 transition-colors cursor-pointer"
          >
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Thông báo lỗi nếu có */}
        {errorMessage && (
          <div className="mt-4 p-3 bg-rose-50 border border-rose-200 rounded-xl flex items-start gap-2.5 text-xs text-rose-700">
            <AlertTriangle className="w-4 h-4 text-rose-600 shrink-0 mt-0.5" />
            <span>{errorMessage}</span>
          </div>
        )}

        {/* Thẻ tóm tắt thông tin yêu cầu */}
        <div className="mt-4 p-3.5 bg-slate-50 rounded-xl border border-slate-200/80 space-y-2 text-xs">
          <div className="flex items-center justify-between">
            <span className="text-slate-500 flex items-center gap-1.5">
              <User className="w-3.5 h-3.5 text-slate-400" /> Người gửi:
            </span>
            <span className="font-semibold text-slate-800">
              {request.requesterName} ({request.requesterEmail})
            </span>
          </div>

          <div className="flex items-center justify-between">
            <span className="text-slate-500 flex items-center gap-1.5">
              <HardDrive className="w-3.5 h-3.5 text-slate-400" /> Dung lượng hiện tại:
            </span>
            <span className="font-semibold text-slate-700">{currentGB !== null ? `${currentGB} GB` : '—'}</span>
          </div>

          <div className="flex items-center justify-between">
            <span className="text-slate-500 flex items-center gap-1.5">
              <HardDrive className="w-3.5 h-3.5 text-blue-500" /> Muốn xin thêm:
            </span>
            <span className="font-bold text-blue-600">+{requestedGB} GB</span>
          </div>

          <div className="flex items-center justify-between">
            <span className="text-slate-500 flex items-center gap-1.5">
              <Calendar className="w-3.5 h-3.5 text-slate-400" /> Thời hạn:
            </span>
            <span className="font-medium text-slate-700">
              {request.isTemporary ? (
                <span className="text-amber-700 font-semibold">
                  Tạm thời đến {request.expiresAt ? new Date(request.expiresAt).toLocaleDateString('vi-VN') : 'N/A'}
                </span>
              ) : (
                'Vĩnh viễn'
              )}
            </span>
          </div>

          <div className="pt-2 border-t border-slate-200/60">
            <span className="text-slate-500 block mb-1 flex items-center gap-1.5">
              <FileText className="w-3.5 h-3.5 text-slate-400" /> Lý do:
            </span>
            <p className="text-slate-700 italic bg-white p-2 rounded-lg border border-slate-200/60">
              "{request.reason}"
            </p>
          </div>
        </div>

        {/* Tab chọn hành động: Duyệt hay Từ chối */}
        <div className="mt-4 flex items-center bg-slate-100 p-1 rounded-full border border-slate-200/80">
          <button
            type="button"
            onClick={() => setMode('approve')}
            className={`flex-1 py-1.5 text-xs font-semibold rounded-full flex items-center justify-center gap-1.5 transition-all cursor-pointer ${
              mode === 'approve'
                ? 'bg-white text-emerald-700 shadow-2xs font-bold'
                : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <CheckCircle2 className="w-3.5 h-3.5 text-emerald-600" />
            <span>Phê duyệt</span>
          </button>
          <button
            type="button"
            onClick={() => setMode('reject')}
            className={`flex-1 py-1.5 text-xs font-semibold rounded-full flex items-center justify-center gap-1.5 transition-all cursor-pointer ${
              mode === 'reject'
                ? 'bg-white text-rose-700 shadow-2xs font-bold'
                : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <XCircle className="w-3.5 h-3.5 text-rose-600" />
            <span>Từ chối</span>
          </button>
        </div>

        {/* Form phê duyệt */}
        {mode === 'approve' && (
          <div className="mt-4 space-y-3 animate-in fade-in duration-150">
            {isShort && remaining !== null && (
              <div className="p-3.5 bg-amber-50 border border-amber-200/80 rounded-2xl text-xs text-amber-900 space-y-2.5">
                <div className="flex items-start gap-2.5">
                  <AlertTriangle className="w-4 h-4 text-amber-600 shrink-0 mt-0.5" />
                  <div>
                    {(request.requesterRole === 'Employee' || request.requesterRole === 'DepartmentAdmin') && (
                      <span className="font-semibold block">
                        Quỹ dung lượng {request.requesterRole === 'Employee' ? 'Phòng ban' : 'Tổ chức'}
                      </span>
                    )}
                    <span>
                      Hiện chỉ còn <strong>{bytesToGB(remaining)} GB</strong> trống, còn thiếu <strong>{bytesToGB(bytesToApprove - remaining)} GB</strong> để cấp đủ.
                    </span>
                  </div>
                </div>
                {request.viewerOwnsSource && !request.viewerHasPendingRequest && (
                  <button
                    type="button"
                    disabled={isLoading}
                    onClick={() => {
                      onRequestTopUp?.(bytesToApprove - remaining);
                      onClose();
                    }}
                    className="px-4 py-1.5 text-xs font-semibold text-white bg-amber-600 hover:bg-amber-700 rounded-full shadow-2xs transition-all cursor-pointer disabled:opacity-50"
                  >
                    Xin thêm từ cấp trên
                  </button>
                )}
                {request.viewerOwnsSource && request.viewerHasPendingRequest && (
                  <p className="font-medium text-amber-800">Bạn đã gửi yêu cầu lên cấp trên, đang chờ duyệt.</p>
                )}
              </div>
            )}
            {/* Provider selector — System admin duyệt TenantAdmin: chọn từ toàn bộ system providers */}
            {showProviderSelector && !useTenantPools && (
              <div className="space-y-2">
                <label className="block text-xs font-semibold text-slate-700">
                  Tài khoản lưu trữ <span className="text-rose-500">*</span>
                </label>
                {isLoadingProviders ? (
                  <div className="flex items-center gap-2 p-3 text-xs text-slate-400">
                    <Loader2 className="w-4 h-4 animate-spin text-indigo-500" />
                    <span>Đang tải danh sách tài khoản lưu trữ...</span>
                  </div>
                ) : providers.length === 0 ? (
                  <div className="p-3 rounded-2xl bg-amber-50 border border-amber-200 text-amber-800 text-xs">
                    Không tìm thấy tài khoản lưu trữ nào. Vui lòng kết nối kho lưu trữ trước.
                  </div>
                ) : (
                  <div className="space-y-1.5">
                    {providers.map((p) => {
                      const isSelected = p.id === storageProviderId;
                      const providerLabel = p.type?.toLowerCase().includes('s3')
                        ? 'Lưu trữ Đám mây (S3)'
                        : p.type?.toLowerCase().includes('minio')
                          ? 'Lưu trữ Cục bộ (MinIO)'
                          : p.type || 'Lưu trữ Đám mây';

                      const availBytes = p.availableToGrantBytes ?? p.unallocatedCapacityBytes;
                      const totalBytes = p.totalCapacityBytes;
                      const availGB = availBytes != null ? bytesToGB(availBytes) : null;
                      const totalBytes2 = totalBytes ?? 0;
                      const usedPct = availBytes != null && totalBytes2 > 0
                        ? Math.round(((totalBytes2 - availBytes) / totalBytes2) * 100)
                        : null;
                      const isInsufficient = availBytes != null && availBytes < bytesToApprove;

                      return (
                        <div
                          key={p.id}
                          onClick={() => { setStorageProviderId(p.id); setErrorMessage(null); }}
                          className={`p-3 rounded-2xl border-2 cursor-pointer transition-all ${
                            isSelected
                              ? 'border-indigo-600 bg-indigo-50/40 shadow-xs'
                              : 'border-slate-200 hover:border-slate-300'
                          }`}
                        >
                          <div className="flex items-center justify-between">
                            <div className="flex items-center gap-2.5">
                              <div className={`p-2 rounded-xl ${isSelected ? 'bg-indigo-600 text-white' : 'bg-slate-100 text-slate-600'}`}>
                                <HardDrive className="w-4 h-4" />
                              </div>
                              <div>
                                <div className="text-xs font-bold text-slate-800">{p.name}</div>
                                <div className="text-[11px] text-slate-500 font-medium">{providerLabel}</div>
                              </div>
                            </div>
                            <div className="text-right text-xs">
                              {availGB != null ? (
                                <>
                                  <span className={`font-bold ${isInsufficient ? 'text-rose-600' : 'text-emerald-600'}`}>
                                    Còn {availGB} GB
                                  </span>
                                  <span className="text-slate-400 text-[11px] block">/ Tổng {p.capacity}</span>
                                </>
                              ) : (
                                <>
                                  <span className="text-slate-400 text-[11px] block">Tổng</span>
                                  <span className="font-semibold text-slate-700">{p.capacity}</span>
                                </>
                              )}
                            </div>
                          </div>
                          {usedPct != null && (
                            <div className="mt-2 h-1.5 rounded-full bg-slate-100 overflow-hidden">
                              <div
                                className={`h-full rounded-full transition-all ${usedPct >= 90 ? 'bg-rose-500' : usedPct >= 70 ? 'bg-amber-500' : 'bg-indigo-500'}`}
                                style={{ width: `${Math.min(usedPct, 100)}%` }}
                              />
                            </div>
                          )}
                          {isInsufficient && (
                            <p className="mt-1.5 text-[11px] text-rose-600 font-medium">
                              Kho này chỉ còn {availGB} GB khả dụng, không đủ cho mức duyệt {bytesToGB(bytesToApprove)} GB.
                            </p>
                          )}
                        </div>
                      );
                    })}
                  </div>
                )}
              </div>
            )}

            {/* Pool selector — TenantAdmin duyệt DeptAdmin: chọn từ quota pool được cấp cho tenant */}
            {showProviderSelector && useTenantPools && (
              <div className="space-y-2">
                <label className="block text-xs font-semibold text-slate-700">
                  Nguồn quota cấp <span className="text-rose-500">*</span>
                  <span className="ml-1.5 text-[11px] font-normal text-slate-400">(chọn pool để lấy dung lượng)</span>
                </label>
                <div className="space-y-1.5">
                  {tenantAllocations!.map((alloc) => {
                    const isSelected = alloc.storageProviderId === storageProviderId;
                    const remainingBytes = alloc.grantedBytes - alloc.allocatedToChildrenBytes;
                    const remainingGB = bytesToGB(remainingBytes);
                    const totalGB = bytesToGB(alloc.grantedBytes);
                    const usedPct = alloc.grantedBytes > 0
                      ? Math.round((alloc.allocatedToChildrenBytes / alloc.grantedBytes) * 100)
                      : 0;
                    const isInsufficient = remainingBytes < bytesToApprove;
                    const providerLabel =
                      alloc.storageProviderType === 1 ? 'Google Drive'
                      : alloc.storageProviderType === 2 ? 'OneDrive'
                      : 'Lưu trữ cục bộ';

                    return (
                      <div
                        key={alloc.storageProviderId}
                        onClick={() => { setStorageProviderId(alloc.storageProviderId); setErrorMessage(null); }}
                        className={`p-3 rounded-2xl border-2 cursor-pointer transition-all ${
                          isSelected
                            ? 'border-indigo-600 bg-indigo-50/40 shadow-xs'
                            : 'border-slate-200 hover:border-slate-300'
                        }`}
                      >
                        <div className="flex items-center justify-between">
                          <div className="flex items-center gap-2.5">
                            <div className={`p-2 rounded-xl ${isSelected ? 'bg-indigo-600 text-white' : 'bg-slate-100 text-slate-600'}`}>
                              <HardDrive className="w-4 h-4" />
                            </div>
                            <div>
                              <div className="text-xs font-bold text-slate-800">{alloc.storageProviderName}</div>
                              <div className="text-[11px] text-slate-500 font-medium">{providerLabel}</div>
                            </div>
                          </div>
                          <div className="text-right text-xs">
                            <span className={`font-bold ${isInsufficient ? 'text-rose-600' : 'text-emerald-600'}`}>
                              Còn {remainingGB} GB
                            </span>
                            <span className="text-slate-400 text-[11px] block">/ {totalGB} GB được cấp</span>
                          </div>
                        </div>
                        {/* Progress bar */}
                        <div className="mt-2 h-1.5 rounded-full bg-slate-100 overflow-hidden">
                          <div
                            className={`h-full rounded-full transition-all ${usedPct >= 90 ? 'bg-rose-500' : usedPct >= 70 ? 'bg-amber-500' : 'bg-indigo-500'}`}
                            style={{ width: `${Math.min(usedPct, 100)}%` }}
                          />
                        </div>
                        {isInsufficient && (
                          <p className="mt-1.5 text-[11px] text-rose-600 font-medium">
                            Pool này chỉ còn {remainingGB} GB, không đủ cho mức duyệt {bytesToGB(bytesToApprove)} GB.
                          </p>
                        )}
                      </div>
                    );
                  })}
                </div>
              </div>
            )}
            <div className="space-y-2">
              <label className="flex items-center gap-2.5 p-3 rounded-2xl border border-slate-200 cursor-pointer hover:bg-slate-50 transition-colors">
                <input
                  type="radio"
                  name="approvalType"
                  checked={approvalType === 'full'}
                  onChange={() => setApprovalType('full')}
                  className="text-blue-600 focus:ring-blue-500 cursor-pointer"
                />
                <div className="text-xs">
                  <span className="font-semibold text-slate-800 block">
                    Duyệt đủ 100% (+{requestedGB} GB)
                  </span>
                  <span className="text-slate-500">
                    Cấp toàn bộ mức dung lượng nhân viên đã yêu cầu
                  </span>
                </div>
              </label>

              <label className="flex items-start gap-2.5 p-3 rounded-2xl border border-slate-200 cursor-pointer hover:bg-slate-50 transition-colors">
                <input
                  type="radio"
                  name="approvalType"
                  checked={approvalType === 'partial'}
                  onChange={() => setApprovalType('partial')}
                  className="text-blue-600 focus:ring-blue-500 mt-1 cursor-pointer"
                />
                <div className="text-xs flex-1">
                  <span className="font-semibold text-slate-800 block">
                    Duyệt một phần (Tùy chỉnh số GB)
                  </span>
                  <span className="text-slate-500 block mb-2">
                    Chỉ cấp một phần dung lượng nếu kho lưu trữ có hạn
                  </span>

                  {approvalType === 'partial' && (
                    <div className="flex items-center gap-2 mt-1">
                      <input
                        type="number"
                        min={1}
                        max={requestedGB}
                        step={1}
                        value={partialGB || ''}
                        onChange={(e) => setPartialGB(Math.max(1, parseInt(e.target.value) || 0))}
                        className="w-32 px-3 py-1.5 text-xs border border-slate-300 rounded-xl focus:outline-none focus:ring-2 focus:ring-blue-500 font-bold text-slate-800 bg-white"
                      />
                      <span className="text-xs text-slate-500 font-medium">GB (Tối đa {requestedGB} GB)</span>
                    </div>
                  )}
                </div>
              </label>
            </div>
          </div>
        )}

        {/* Form từ chối */}
        {mode === 'reject' && (
          <div className="mt-4 space-y-2 animate-in fade-in duration-150">
            <label className="block text-xs font-semibold text-slate-700">
              Lý do từ chối <span className="text-rose-500">*</span>
            </label>
            <textarea
              required
              rows={3}
              value={rejectionReason}
              onChange={(e) => setRejectionReason(e.target.value)}
              placeholder="Nhập lý do từ chối (ví dụ: Dung lượng phòng ban hiện tại đã đạt ngưỡng tối đa, vui lòng dọn dẹp tài liệu cũ...)"
              className="w-full px-3 py-2 text-xs border border-slate-200 rounded-xl focus:outline-none focus:ring-2 focus:ring-rose-500 focus:border-transparent resize-none"
            />
          </div>
        )}

        {/* Footer actions */}
        <div className="flex items-center justify-between gap-2.5 pt-4 mt-5 border-t border-slate-100 flex-wrap">
          {mode === 'approve' && isShort && !showProviderSelector ? (
            <span className="text-[11px] text-amber-700 font-medium">
              * Quỹ chưa đủ dung lượng để duyệt mức này.
            </span>
          ) : (
            <span />
          )}

          <div className="flex items-center gap-2.5 ml-auto">
            <button
              type="button"
              disabled={isLoading}
              onClick={onClose}
              className="px-5 py-2 text-xs font-semibold text-slate-600 hover:text-slate-800 rounded-full hover:bg-slate-100 transition-colors cursor-pointer"
            >
              Đóng
            </button>

            {mode === 'approve' ? (
              <button
                type="button"
                disabled={isLoading || (isShort && !showProviderSelector)}
                onClick={handleApprove}
                className="px-6 py-2 text-xs font-semibold text-white bg-emerald-600 hover:bg-emerald-700 rounded-full shadow-sm transition-all disabled:opacity-50 flex items-center gap-1.5 cursor-pointer"
              >
                {isLoading ? (
                  <span>Đang xử lý...</span>
                ) : (
                  <span>Xác nhận Duyệt ({approvalType === 'full' ? `+${requestedGB} GB` : `+${partialGB} GB`})</span>
                )}
              </button>
            ) : (
              <button
                type="button"
                disabled={isLoading || !rejectionReason.trim()}
                onClick={handleReject}
                className="px-6 py-2 text-xs font-semibold text-white bg-rose-600 hover:bg-rose-700 rounded-full shadow-sm transition-all disabled:opacity-50 flex items-center gap-1.5 cursor-pointer"
              >
                {isLoading ? <span>Đang xử lý...</span> : <span>Xác nhận Từ chối</span>}
              </button>
            )}
          </div>
        </div>
      </div>
    </div>
  );
};
