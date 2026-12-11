import React, { useState, useEffect } from 'react';
import {
  X,
  Clock,
  AlertCircle,
  PlusCircle,
  MinusCircle,
  Loader2,
} from 'lucide-react';
import { documentApi } from '../api/documentApi';
import { DocumentDetailsDto } from '../types/document.types';
import { useRetentionPolicy } from '@/components/upload/RetentionSelector';

interface ExtendRetentionModalProps {
  details: DocumentDetailsDto | null;
  fileId?: string | null;
  isOpen: boolean;
  onClose: () => void;
  onSuccess?: () => void;
}

export type RetentionDurationUnit = 'days' | 'months' | 'years';

export const ExtendRetentionModal: React.FC<ExtendRetentionModalProps> = ({
  details,
  fileId,
  isOpen,
  onClose,
  onSuccess,
}) => {
  const policy = useRetentionPolicy();
  const maxDays = policy.maxRetentionDays;
  const maxYears = Math.max(1, Math.round(maxDays / 365));
  const maxMonths = Math.max(1, Math.round(maxDays / 30));

  const [mode, setMode] = useState<'extend' | 'reduce'>('extend');
  const [durationValue, setDurationValue] = useState<number>(1);
  const [durationUnit, setDurationUnit] = useState<RetentionDurationUnit>('months');
  const [currentDetails, setCurrentDetails] = useState<DocumentDetailsDto | null>(details);
  const [isFetching, setIsFetching] = useState(false);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [errorMessage, setErrorMessage] = useState('');

  const targetFileId =
    fileId ||
    (typeof details === 'string' ? details : (details as any)?.fileId || (details as any)?.id) ||
    currentDetails?.fileId;

  useEffect(() => {
    if (!isOpen) {
      setCurrentDetails(null);
      setErrorMessage('');
      setIsFetching(false);
      setMode('extend');
      setDurationValue(1);
      setDurationUnit('months');
      return;
    }

    if (typeof details === 'object' && details !== null && details.fileId) {
      setCurrentDetails(details);
      return;
    }

    if (targetFileId) {
      let isMounted = true;
      setIsFetching(true);
      setErrorMessage('');

      documentApi
        .getDocumentDetails(targetFileId)
        .then((data) => {
          if (isMounted) setCurrentDetails(data);
        })
        .catch((err) => {
          if (isMounted) {
            console.error('Lỗi khi nạp chi tiết để gia hạn:', err);
            setErrorMessage('Không thể tải thông tin hạn lưu trữ hiện tại của tài liệu.');
          }
        })
        .finally(() => {
          if (isMounted) setIsFetching(false);
        });

      return () => {
        isMounted = false;
      };
    }
  }, [isOpen, details, fileId, targetFileId]);

  if (!isOpen || !targetFileId) return null;

  const activeDetails = currentDetails || (typeof details === 'object' ? details : null);
  const currentExpiry = activeDetails?.expiresAt ? new Date(activeDetails.expiresAt) : null;
  const now = new Date();
  const baseDate = currentExpiry && currentExpiry > now ? currentExpiry : now;

  const currentDaysRemaining = currentExpiry
    ? Math.max(0, Math.ceil((currentExpiry.getTime() - now.getTime()) / (1000 * 60 * 60 * 24)))
    : 0;

  // Tính toán mốc ngày và số ngày còn lại sau khi gia hạn / rút ngắn
  const calculateTargetExpiry = (): {
    newExpiryDate: Date;
    newDaysRemaining: number;
    additionalDays: number;
  } => {
    const val = Math.max(1, durationValue || 1);
    const target =
      mode === 'extend'
        ? new Date(baseDate.getTime())
        : new Date((currentExpiry || now).getTime());

    if (mode === 'extend') {
      if (durationUnit === 'years') {
        target.setFullYear(target.getFullYear() + val);
      } else if (durationUnit === 'months') {
        target.setMonth(target.getMonth() + val);
      } else {
        target.setDate(target.getDate() + val);
      }
    } else {
      if (durationUnit === 'years') {
        target.setFullYear(target.getFullYear() - val);
      } else if (durationUnit === 'months') {
        target.setMonth(target.getMonth() - val);
      } else {
        target.setDate(target.getDate() - val);
      }
    }

    const newDays = Math.max(0, Math.ceil((target.getTime() - now.getTime()) / (1000 * 60 * 60 * 24)));
    const addDays = Math.max(1, Math.round((target.getTime() - baseDate.getTime()) / (1000 * 60 * 60 * 24)));

    return {
      newExpiryDate: target,
      newDaysRemaining: newDays,
      additionalDays: addDays,
    };
  };

  const { newExpiryDate, newDaysRemaining, additionalDays } = calculateTargetExpiry();

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setErrorMessage('');

    if (mode === 'reduce') {
      if (newExpiryDate <= now || newDaysRemaining < 1) {
        setErrorMessage('Thời hạn sau khi rút ngắn phải còn lại ít nhất 1 ngày kể từ hôm nay.');
        return;
      }
    } else {
      if (additionalDays <= 0) {
        setErrorMessage('Thời gian gia hạn thêm phải lớn hơn 0.');
        return;
      }
    }

    setIsSubmitting(true);

    try {
      if (mode === 'extend') {
        await documentApi.extendRetention({
          fileId: targetFileId,
          additionalDays,
        });
      } else {
        await documentApi.updateRetention({
          fileId: targetFileId,
          expiresAtUtc: newExpiryDate.toISOString(),
        });
      }

      if (onSuccess) {
        onSuccess();
      }
      onClose();
    } catch (err: any) {
      const msg =
        err?.response?.data?.detail ||
        err?.response?.data?.message ||
        err?.message ||
        'Đã có lỗi xảy ra khi điều chỉnh thời hạn lưu trữ.';
      setErrorMessage(msg);
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-slate-900/60 backdrop-blur-xs animate-in fade-in overflow-y-auto">
      <div className="bg-white rounded-2xl max-w-md w-full border border-slate-200 shadow-2xl overflow-hidden my-8">
        {/* Header */}
        <div className="flex items-center justify-between px-6 py-4 border-b border-slate-100 bg-slate-50/50">
          <div className="flex items-center gap-3">
            <div className="w-9 h-9 rounded-2xl bg-blue-600 text-white flex items-center justify-center shadow-md shadow-blue-500/20">
              <Clock className="w-5 h-5" />
            </div>
            <div>
              <h3 className="text-base font-bold text-slate-900">Điều Chỉnh Thời Hạn Lưu Trữ</h3>
              <p className="text-xs text-slate-500 truncate max-w-xs" title={activeDetails?.fileName}>
                {activeDetails?.fileName || 'Cập nhật vòng đời tệp tin'}
              </p>
            </div>
          </div>
          <button
            onClick={onClose}
            disabled={isSubmitting}
            className="text-slate-400 hover:text-slate-600 p-1.5 rounded-full hover:bg-slate-100 transition-colors cursor-pointer"
          >
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Body */}
        {isFetching ? (
          <div className="py-16 flex flex-col items-center justify-center gap-3 text-slate-500">
            <Loader2 className="w-8 h-8 text-blue-600 animate-spin" />
            <p className="text-sm font-medium">Đang kiểm tra thời hạn lưu trữ của tệp...</p>
          </div>
        ) : (
          <form onSubmit={handleSubmit} className="p-6 space-y-4">
            {errorMessage && (
              <div className="flex items-start gap-2.5 p-3 rounded-2xl bg-rose-50 border border-rose-200 text-rose-700 text-sm">
                <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
                <span>{errorMessage}</span>
              </div>
            )}

            {/* Toggle 2 chế độ: Gia hạn thêm (+) vs Rút ngắn hạn (-) */}
            <div className="grid grid-cols-2 gap-1.5 p-1 rounded-xl bg-slate-100 border border-slate-200/80 text-xs font-semibold">
              <button
                type="button"
                onClick={() => {
                  setMode('extend');
                  setErrorMessage('');
                }}
                className={`py-2 px-3 rounded-lg transition-all cursor-pointer inline-flex items-center justify-center gap-1.5 ${mode === 'extend'
                    ? 'bg-white text-blue-700 shadow-xs'
                    : 'text-slate-600 hover:text-slate-900'
                  }`}
              >
                <PlusCircle className="w-3.5 h-3.5" />
                <span>Gia hạn thêm</span>
              </button>
              <button
                type="button"
                onClick={() => {
                  setMode('reduce');
                  setErrorMessage('');
                }}
                className={`py-2 px-3 rounded-lg transition-all cursor-pointer inline-flex items-center justify-center gap-1.5 ${mode === 'reduce'
                    ? 'bg-white text-amber-700 shadow-xs'
                    : 'text-slate-600 hover:text-slate-900'
                  }`}
              >
                <MinusCircle className="w-3.5 h-3.5" />
                <span>Rút ngắn hạn</span>
              </button>
            </div>

            {/* Ô nhập thời gian: Ngày, Tháng, Năm */}
            <div className="space-y-1.5">
              <label htmlFor="duration-value-input" className="block text-xs font-semibold text-slate-700 uppercase tracking-wider">
                {mode === 'extend' ? 'Thời gian muốn gia hạn thêm:' : 'Thời gian muốn rút ngắn:'}
              </label>
              <div className="flex items-center gap-2">
                <input
                  id="duration-value-input"
                  type="number"
                  min={1}
                  max={durationUnit === 'years' ? maxYears : durationUnit === 'months' ? maxMonths : maxDays}
                  value={durationValue}
                  onChange={(e) => setDurationValue(Math.max(1, Number(e.target.value)))}
                  disabled={isSubmitting}
                  className="w-28 px-3.5 py-2 rounded-xl border border-slate-300 bg-white text-sm font-semibold text-slate-900 focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500 outline-none text-center shadow-2xs"
                />
                <select
                  aria-label="Đơn vị thời gian"
                  value={durationUnit}
                  onChange={(e) => setDurationUnit(e.target.value as RetentionDurationUnit)}
                  disabled={isSubmitting}
                  className="px-3.5 py-2 rounded-xl border border-slate-300 bg-white text-xs font-semibold text-slate-700 focus:ring-2 focus:ring-blue-500/20 focus:border-blue-500 outline-none cursor-pointer shadow-2xs"
                >
                  <option value="days">Ngày</option>
                  <option value="months">Tháng</option>
                  <option value="years">Năm</option>
                </select>
              </div>
            </div>

            {/* Khối trực quan so sánh: Hạn hiện tại ➔ Sau khi điều chỉnh (Bỏ chênh lệch, hiển thị rõ số ngày còn lại) */}
            <div className={`p-4 rounded-2xl border space-y-2 text-xs ${mode === 'reduce'
                ? 'bg-amber-50/70 border-amber-200/80'
                : 'bg-blue-50/70 border-blue-200/80'
              }`}>
              <div className="flex items-center justify-between gap-2">
                <div className="space-y-0.5 min-w-0">
                  <p className="text-[11px] text-slate-500 font-medium">Hạn hiện tại</p>
                  <p className="font-semibold text-slate-800 text-xs">
                    {currentExpiry ? (
                      <>
                        Còn <span className="font-bold text-slate-900">{currentDaysRemaining}</span> ngày
                        <span className="text-slate-500 block text-[11px]">({currentExpiry.toLocaleDateString('vi-VN')})</span>
                      </>
                    ) : (
                      'Không giới hạn'
                    )}
                  </p>
                </div>

                <div className="text-blue-500 font-bold px-3 text-base shrink-0">➔</div>

                <div className="space-y-0.5 text-right min-w-0">
                  <p className="text-[11px] text-blue-600 font-semibold">
                    {mode === 'extend' ? 'Sau khi gia hạn' : 'Sau khi rút ngắn'}
                  </p>
                  <p className="font-bold text-blue-900 text-sm">
                    Còn <span className="text-base text-blue-700">{newDaysRemaining}</span> ngày
                    <span className="text-blue-600/80 block text-[11px] font-normal">
                      ({newExpiryDate.toLocaleDateString('vi-VN')})
                    </span>
                  </p>
                </div>
              </div>
            </div>

            <p className="text-[11px] text-slate-500 leading-relaxed">
              * Mốc cảnh báo nhắc trước khi hết hạn sẽ tự động được thiết lập lại theo chu kỳ mới.
            </p>

            {/* Actions */}
            <div className="flex items-center justify-end gap-3 pt-3 border-t border-slate-100">
              <button
                type="button"
                onClick={onClose}
                disabled={isSubmitting}
                className="px-4 py-2 text-sm font-semibold text-slate-600 hover:text-slate-800 rounded-full cursor-pointer transition-colors"
              >
                Hủy
              </button>
              <button
                type="submit"
                disabled={isSubmitting}
                className={`flex items-center gap-2 px-5 py-2 text-sm font-semibold text-white rounded-full shadow-md transition-all cursor-pointer disabled:opacity-50 ${mode === 'reduce'
                    ? 'bg-amber-600 hover:bg-amber-700 shadow-amber-500/20'
                    : 'bg-blue-600 hover:bg-blue-700 shadow-blue-500/20'
                  }`}
              >
                {isSubmitting ? (
                  <Loader2 className="w-4 h-4 animate-spin" />
                ) : mode === 'reduce' ? (
                  <MinusCircle className="w-4 h-4" />
                ) : (
                  <PlusCircle className="w-4 h-4" />
                )}
                <span>
                  {isSubmitting
                    ? 'Đang lưu...'
                    : mode === 'reduce'
                      ? 'Xác nhận rút ngắn'
                      : 'Xác nhận gia hạn'}
                </span>
              </button>
            </div>
          </form>
        )}
      </div>
    </div>
  );
};
