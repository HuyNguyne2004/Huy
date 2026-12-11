import React, { useState, useEffect, useCallback, useRef } from 'react';
import {
  Clock,
  RefreshCw,
  HardDrive,
  Inbox,
  CheckCircle2,
  XCircle,
  Ban,
  Pencil,
  X,
  AlertCircle,
  Sparkles,
} from 'lucide-react';
import { quotaApi } from '../api/quotaApi';
import { QuotaRequestDto, QuotaRequestStatus } from '../types/quota.types';
import { QuotaStatusBadge } from './QuotaStatusBadge';
import { QuotaUnit, unitToBytes, formatQuotaAuto, UNIT_BYTES } from '@/utils/quotaUnitUtils';

interface MyQuotaRequestsPanelProps {
  onShowToast?: (message: string, type: 'success' | 'error' | 'info') => void;
  /** Gọi lại mỗi khi hủy/sửa thành công để cha biết cập nhật banner */
  onMutateSuccess?: () => void;
}

const STATUS_FILTERS: { label: string; value: QuotaRequestStatus | '' }[] = [
  { label: 'Tất cả', value: '' },
  { label: 'Chờ duyệt', value: 'Pending' },
  { label: 'Đã duyệt', value: 'Approved' },
  { label: 'Duyệt một phần', value: 'PartiallyApproved' },
  { label: 'Từ chối', value: 'Rejected' },
  { label: 'Đã hủy', value: 'Cancelled' },
];

const PAGE_SIZE = 8;

/** Inline edit modal — chỉnh sửa yêu cầu Pending đang chọn */
const EditRequestModal: React.FC<{
  request: QuotaRequestDto;
  onClose: () => void;
  onSuccess: (updated: QuotaRequestDto) => void;
  onShowToast?: (message: string, type: 'success' | 'error' | 'info') => void;
}> = ({ request, onClose, onSuccess, onShowToast }) => {
  const initUnit: QuotaUnit = request.requestedAdditionalBytes < UNIT_BYTES.GB ? 'MB' : 'GB';
  const initAmount =
    initUnit === 'MB'
      ? Math.max(1, Math.ceil(request.requestedAdditionalBytes / UNIT_BYTES.MB))
      : Math.ceil(request.requestedAdditionalBytes / UNIT_BYTES.GB);

  const [amount, setAmount] = useState<number>(initAmount);
  const [unit, setUnit] = useState<QuotaUnit>(initUnit);
  const [reason, setReason] = useState(request.reason);
  const [isSaving, setIsSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const quickChoices: { amount: number; unit: QuotaUnit }[] =
    request.requestedAdditionalBytes < UNIT_BYTES.GB
      ? [100, 250, 500, 750].map((a) => ({ amount: a, unit: 'MB' as QuotaUnit }))
      : [2, 5, 10, 20, 50].map((a) => ({ amount: a, unit: 'GB' as QuotaUnit }));

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    const bytes = Math.round(unitToBytes(amount, unit));
    if (bytes <= 0) {
      setError('Dung lượng yêu cầu phải lớn hơn 0.');
      return;
    }
    if (!reason.trim()) {
      setError('Vui lòng nêu rõ lý do.');
      return;
    }
    try {
      setIsSaving(true);
      const updated = await quotaApi.updateRequest(request.id, {
        requestedAdditionalBytes: bytes,
        reason: reason.trim(),
      });
      onSuccess(updated);
      onShowToast?.('Đã cập nhật yêu cầu thành công.', 'success');
    } catch (err: any) {
      const msg =
        err?.response?.data?.error ||
        err?.response?.data?.message ||
        err?.message ||
        'Không thể cập nhật yêu cầu.';
      setError(msg);
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-slate-900/50 backdrop-blur-xs">
      <div
        role="dialog"
        aria-modal="true"
        className="bg-white rounded-2xl max-w-md w-full border border-slate-200 shadow-2xl p-6 animate-in fade-in zoom-in-95 duration-200"
      >
        <div className="flex items-center justify-between pb-4 border-b border-slate-100">
          <div className="flex items-center gap-3">
            <div className="w-9 h-9 rounded-xl bg-blue-50 text-blue-600 flex items-center justify-center">
              <Pencil className="w-4 h-4" />
            </div>
            <div>
              <h3 className="font-bold text-slate-900 text-sm">Chỉnh sửa yêu cầu</h3>
              <p className="text-[11px] text-slate-500">Đổi dung lượng hoặc lý do xin thêm</p>
            </div>
          </div>
          <button
            onClick={onClose}
            disabled={isSaving}
            className="p-1.5 text-slate-400 hover:text-slate-600 rounded-full hover:bg-slate-100 transition-colors cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        {error && (
          <div className="mt-4 p-3 bg-rose-50 border border-rose-200 rounded-xl flex items-start gap-2 text-xs text-rose-700">
            <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
            <span>{error}</span>
          </div>
        )}

        <form onSubmit={handleSubmit} className="mt-4 space-y-4">
          <div>
            <label className="block text-xs font-semibold text-slate-700 mb-1.5">
              Dung lượng mới muốn xin thêm
            </label>
            <div className="flex gap-2">
              <input
                type="number"
                min={1}
                step="any"
                required
                value={amount || ''}
                onChange={(e) => setAmount(Math.max(0, parseFloat(e.target.value) || 0))}
                className="flex-1 px-3 py-2 text-sm border border-slate-200 rounded-xl focus:outline-none focus:ring-2 focus:ring-blue-500 font-medium"
              />
              <select
                value={unit}
                onChange={(e) => setUnit(e.target.value as QuotaUnit)}
                className="px-3 py-2 text-sm border border-slate-200 rounded-xl focus:outline-none focus:ring-2 focus:ring-blue-500 font-semibold text-slate-700 bg-white cursor-pointer"
              >
                <option value="MB">MB</option>
                <option value="GB">GB</option>
              </select>
            </div>
            <div className="mt-1 text-[11px] text-slate-500">
              Tương đương {formatQuotaAuto(unitToBytes(amount || 0, unit))}
            </div>
            <div className="flex items-center gap-1.5 mt-2 flex-wrap">
              <span className="text-[11px] text-slate-500 flex items-center gap-1 font-medium">
                <Sparkles className="w-3 h-3 text-amber-500" /> Chọn nhanh:
              </span>
              {quickChoices.map(({ amount: a, unit: u }) => (
                <button
                  type="button"
                  key={`${a}${u}`}
                  onClick={() => { setAmount(a); setUnit(u); }}
                  className={`px-2.5 py-0.5 text-xs font-semibold rounded-full border transition-all cursor-pointer ${
                    amount === a && unit === u
                      ? 'bg-blue-600 text-white border-blue-600'
                      : 'bg-white text-slate-600 border-slate-200 hover:border-blue-300 hover:bg-blue-50/50'
                  }`}
                >
                  +{a} {u}
                </button>
              ))}
            </div>
          </div>

          <div>
            <label className="block text-xs font-semibold text-slate-700 mb-1.5">
              Lý do <span className="text-rose-500">*</span>
            </label>
            <textarea
              required
              rows={3}
              value={reason}
              onChange={(e) => setReason(e.target.value)}
              className="w-full px-3 py-2 text-xs border border-slate-200 rounded-xl focus:outline-none focus:ring-2 focus:ring-blue-500 resize-none"
            />
          </div>

          <div className="flex justify-end gap-2.5 pt-3 border-t border-slate-100">
            <button
              type="button"
              disabled={isSaving}
              onClick={onClose}
              className="px-4 py-2 text-xs font-semibold text-slate-600 hover:text-slate-800 rounded-full hover:bg-slate-100 transition-colors cursor-pointer"
            >
              Hủy bỏ
            </button>
            <button
              type="submit"
              disabled={isSaving}
              className="px-5 py-2 text-xs font-semibold text-white bg-blue-600 hover:bg-blue-700 rounded-full shadow-sm transition-all disabled:opacity-50 flex items-center gap-1.5 cursor-pointer"
            >
              {isSaving ? (
                <>
                  <span className="w-3 h-3 border-2 border-white/30 border-t-white rounded-full animate-spin" />
                  <span>Đang lưu...</span>
                </>
              ) : (
                'Lưu thay đổi'
              )}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
};

export const MyQuotaRequestsPanel: React.FC<MyQuotaRequestsPanelProps> = ({
  onShowToast,
  onMutateSuccess,
}) => {
  const [requests, setRequests] = useState<QuotaRequestDto[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);
  const [statusFilter, setStatusFilter] = useState<QuotaRequestStatus | ''>('');
  const [isLoading, setIsLoading] = useState(true);
  const [cancellingId, setCancellingId] = useState<string | null>(null);
  const [editingRequest, setEditingRequest] = useState<QuotaRequestDto | null>(null);

  const notify = (message: string, type: 'success' | 'error' | 'info') =>
    onShowToast?.(message, type);

  const fetchRequests = useCallback(async (pg: number, status: QuotaRequestStatus | '') => {
    setIsLoading(true);
    try {
      const data = await quotaApi.getMyRequests(status, pg, PAGE_SIZE);
      setRequests(data.items);
      setTotalCount(data.totalCount);
    } catch {
      notify('Không thể tải danh sách yêu cầu.', 'error');
    } finally {
      setIsLoading(false);
    }
  }, []);

  useEffect(() => {
    fetchRequests(page, statusFilter);
  }, [fetchRequests, page, statusFilter]);

  const handleFilterChange = (value: QuotaRequestStatus | '') => {
    setStatusFilter(value);
    setPage(1);
  };

  const handleCancel = async (req: QuotaRequestDto) => {
    if (!window.confirm(`Bạn có chắc muốn hủy yêu cầu xin thêm ${formatQuotaAuto(req.requestedAdditionalBytes)} không?`)) return;
    setCancellingId(req.id);
    try {
      await quotaApi.cancelRequest(req.id);
      notify('Đã hủy yêu cầu tăng dung lượng.', 'success');
      onMutateSuccess?.();
      fetchRequests(page, statusFilter);
    } catch (err: any) {
      const msg = err?.response?.data?.error || err?.message || 'Không thể hủy yêu cầu.';
      notify(msg, 'error');
    } finally {
      setCancellingId(null);
    }
  };

  const handleEditSuccess = (updated: QuotaRequestDto) => {
    setEditingRequest(null);
    onMutateSuccess?.();
    setRequests((prev) => prev.map((r) => (r.id === updated.id ? updated : r)));
  };

  const totalPages = Math.max(1, Math.ceil(totalCount / PAGE_SIZE));

  return (
    <>
      <div className="bg-white rounded-2xl border border-slate-200/80 shadow-xs overflow-hidden">
        {/* Header */}
        <div className="p-4 sm:p-5 border-b border-slate-100 flex items-center justify-between flex-wrap gap-3">
          <div className="flex items-center gap-3">
            <div className="w-9 h-9 rounded-xl bg-indigo-50 text-indigo-600 flex items-center justify-center">
              <HardDrive className="w-5 h-5" />
            </div>
            <div>
              <h3 className="font-bold text-slate-800 text-sm">Yêu cầu tăng quota của tôi</h3>
              <p className="text-xs text-slate-500">
                Toàn bộ lịch sử yêu cầu bạn đã gửi — {totalCount} yêu cầu
              </p>
            </div>
          </div>
          <button
            onClick={() => fetchRequests(page, statusFilter)}
            disabled={isLoading}
            className="inline-flex items-center gap-1.5 px-3.5 py-1.5 text-xs font-semibold text-slate-600 hover:text-slate-800 bg-white hover:bg-slate-50 border border-slate-200 rounded-full shadow-2xs transition-all cursor-pointer"
          >
            <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin text-blue-600' : ''}`} />
            <span>Làm mới</span>
          </button>
        </div>

        {/* Filter chips */}
        <div className="px-4 py-3 border-b border-slate-100 flex items-center gap-2 flex-wrap">
          {STATUS_FILTERS.map(({ label, value }) => (
            <button
              key={value}
              onClick={() => handleFilterChange(value)}
              className={`px-3 py-1 text-xs font-semibold rounded-full border transition-all cursor-pointer ${
                statusFilter === value
                  ? 'bg-indigo-600 text-white border-indigo-600 shadow-xs'
                  : 'bg-white text-slate-600 border-slate-200 hover:border-indigo-300 hover:bg-indigo-50/50'
              }`}
            >
              {label}
            </button>
          ))}
        </div>

        {/* Content */}
        {isLoading ? (
          <div className="p-10 text-center text-xs text-slate-400">
            <div className="w-6 h-6 border-2 border-indigo-600/30 border-t-indigo-600 rounded-full animate-spin mx-auto mb-2" />
            <span>Đang tải danh sách yêu cầu...</span>
          </div>
        ) : requests.length === 0 ? (
          <div className="p-12 text-center">
            <div className="w-12 h-12 rounded-2xl bg-slate-50 text-slate-400 flex items-center justify-center mx-auto mb-3">
              <Inbox className="w-6 h-6" />
            </div>
            <h4 className="text-sm font-semibold text-slate-700">Không có yêu cầu nào</h4>
            <p className="text-xs text-slate-400 mt-1">
              {statusFilter ? 'Không có yêu cầu nào ở trạng thái này.' : 'Bạn chưa gửi yêu cầu tăng dung lượng nào.'}
            </p>
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-left border-collapse text-xs">
              <thead>
                <tr className="bg-slate-50/75 border-b border-slate-200 text-slate-500 font-semibold uppercase tracking-wider text-[11px]">
                  <th className="py-3 px-4">Ngày gửi</th>
                  <th className="py-3 px-4">Xin thêm</th>
                  <th className="py-3 px-4">Lý do</th>
                  <th className="py-3 px-4">Người duyệt</th>
                  <th className="py-3 px-4">Trạng thái</th>
                  <th className="py-3 px-4">Kết quả</th>
                  <th className="py-3 px-4 text-right">Thao tác</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {requests.map((req) => {
                  const isPending = req.status === 'Pending';
                  const isCancelling = cancellingId === req.id;
                  const formattedDate = new Date(req.createdAt).toLocaleDateString('vi-VN', {
                    day: '2-digit',
                    month: '2-digit',
                    year: 'numeric',
                  });

                  return (
                    <tr key={req.id} className="hover:bg-slate-50/60 transition-colors">
                      {/* Ngày gửi */}
                      <td className="py-3.5 px-4 text-slate-500 text-[11px] whitespace-nowrap">
                        {formattedDate}
                        {isPending && (
                          <span className="block mt-0.5 text-amber-600 font-medium flex items-center gap-0.5">
                            <Clock className="w-3 h-3 inline" /> Đang chờ
                          </span>
                        )}
                      </td>

                      {/* Xin thêm */}
                      <td className="py-3.5 px-4">
                        <span className="inline-flex items-center gap-1 font-bold text-blue-700 bg-blue-50 px-2.5 py-0.5 rounded-full border border-blue-100">
                          +{formatQuotaAuto(req.requestedAdditionalBytes)}
                        </span>
                      </td>

                      {/* Lý do */}
                      <td className="py-3.5 px-4 max-w-[200px]">
                        <p className="text-slate-700 truncate" title={req.reason}>
                          {req.reason}
                        </p>
                      </td>

                      {/* Người duyệt */}
                      <td className="py-3.5 px-4 text-slate-600">
                        {req.approverName || '—'}
                      </td>

                      {/* Trạng thái */}
                      <td className="py-3.5 px-4">
                        <QuotaStatusBadge status={req.status} />
                      </td>

                      {/* Kết quả */}
                      <td className="py-3.5 px-4">
                        {(req.status === 'Approved' || req.status === 'PartiallyApproved') && req.approvedAdditionalBytes ? (
                          <span className="text-emerald-700 font-semibold flex items-center gap-1 text-[11px]">
                            <CheckCircle2 className="w-3.5 h-3.5" />
                            +{formatQuotaAuto(req.approvedAdditionalBytes)}
                          </span>
                        ) : req.status === 'Rejected' ? (
                          <span className="text-rose-600 flex items-center gap-1 text-[11px]" title={req.rejectionReason || ''}>
                            <XCircle className="w-3.5 h-3.5" />
                            {req.rejectionReason ? (
                              <span className="max-w-[120px] truncate">{req.rejectionReason}</span>
                            ) : (
                              'Từ chối'
                            )}
                          </span>
                        ) : (
                          <span className="text-slate-400 text-[11px]">—</span>
                        )}
                      </td>

                      {/* Thao tác */}
                      <td className="py-3.5 px-4 text-right whitespace-nowrap">
                        {isPending ? (
                          <div className="inline-flex items-center gap-1.5">
                            <button
                              onClick={() => setEditingRequest(req)}
                              className="inline-flex items-center gap-1 px-2.5 py-1.5 text-xs font-semibold text-slate-700 bg-slate-50 hover:bg-blue-50 hover:text-blue-700 border border-slate-200 rounded-lg transition-colors cursor-pointer"
                            >
                              <Pencil className="w-3 h-3" />
                              Sửa
                            </button>
                            <button
                              onClick={() => handleCancel(req)}
                              disabled={isCancelling}
                              className="inline-flex items-center gap-1 px-2.5 py-1.5 text-xs font-semibold text-rose-600 bg-rose-50 hover:bg-rose-100 border border-rose-200 rounded-lg transition-colors cursor-pointer disabled:opacity-50"
                            >
                              {isCancelling ? (
                                <span className="w-3 h-3 border border-rose-400 border-t-transparent rounded-full animate-spin" />
                              ) : (
                                <Ban className="w-3 h-3" />
                              )}
                              Hủy
                            </button>
                          </div>
                        ) : (
                          <span className="text-slate-300 text-[11px]">—</span>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}

        {/* Pagination */}
        {totalPages > 1 && (
          <div className="px-4 py-3 border-t border-slate-100 flex items-center justify-between text-xs text-slate-500">
            <span>
              Trang {page}/{totalPages} · {totalCount} yêu cầu
            </span>
            <div className="flex items-center gap-1.5">
              <button
                onClick={() => setPage((p) => Math.max(1, p - 1))}
                disabled={page <= 1 || isLoading}
                className="px-3 py-1 rounded-lg border border-slate-200 bg-white hover:bg-slate-50 disabled:opacity-40 cursor-pointer"
              >
                ‹ Trước
              </button>
              <button
                onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
                disabled={page >= totalPages || isLoading}
                className="px-3 py-1 rounded-lg border border-slate-200 bg-white hover:bg-slate-50 disabled:opacity-40 cursor-pointer"
              >
                Sau ›
              </button>
            </div>
          </div>
        )}
      </div>

      {/* Edit modal */}
      {editingRequest && (
        <EditRequestModal
          request={editingRequest}
          onClose={() => setEditingRequest(null)}
          onSuccess={handleEditSuccess}
          onShowToast={onShowToast}
        />
      )}
    </>
  );
};
