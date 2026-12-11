import React, { useState, useEffect } from 'react';
import { X, Layers, CheckCircle2, AlertCircle, Loader2 } from 'lucide-react';
import { StorageProviderItem } from '../types';
import { updateStorageProviderHeadroomApi } from '../api/systemAdminCommands';
import { QuotaUnitInput } from '@/components/common/QuotaUnitInput';
import type { QuotaUnit } from '@/utils/quotaUnitUtils';

interface EditHeadroomModalProps {
  isOpen: boolean;
  onClose: () => void;
  onSuccess: (message: string) => void;
  provider: StorageProviderItem | null;
}

export const EditHeadroomModal: React.FC<EditHeadroomModalProps> = ({
  isOpen,
  onClose,
  onSuccess,
  provider,
}) => {
  const [percentStr, setPercentStr] = useState('');
  const [capValue, setCapValue] = useState(0);
  const [capUnit, setCapUnit] = useState<QuotaUnit>('GB');
  const [capBytes, setCapBytes] = useState(0);
  const [isSaving, setIsSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (provider && isOpen) {
      setPercentStr(provider.headroomPercent != null ? String(provider.headroomPercent) : '');
      const initBytes = provider.headroomCapBytes ?? 0;
      if (initBytes > 0) {
        const gb = initBytes / (1024 ** 3);
        setCapValue(parseFloat(gb.toFixed(2)));
        setCapUnit('GB');
        setCapBytes(initBytes);
      } else {
        setCapValue(0);
        setCapUnit('GB');
        setCapBytes(0);
      }
      setError(null);
    }
  }, [provider, isOpen]);

  if (!isOpen || !provider) return null;

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);

    const percent = percentStr.trim() === '' ? null : Number(percentStr);
    if (percent !== null && (isNaN(percent) || percent < 0 || percent > 100)) {
      setError('Tỉ lệ khoảng chừa phải từ 0 đến 100.');
      return;
    }

    const headroomCapBytes = capBytes > 0 ? capBytes : null;

    setIsSaving(true);
    try {
      await updateStorageProviderHeadroomApi(provider.id, {
        headroomPercent: percent,
        headroomCapBytes,
      });
      onSuccess(`Đã cập nhật khoảng chừa cho ${provider.name} thành công!`);
      onClose();
    } catch (err: any) {
      setError(err?.response?.data?.message || err?.message || 'Lỗi khi cập nhật khoảng chừa.');
    } finally {
      setIsSaving(false);
    }
  };

  const isDefault = percentStr.trim() === '' && capBytes === 0;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-slate-900/50 backdrop-blur-xs animate-in fade-in duration-200">
      <div className="bg-white rounded-2xl shadow-xl border border-slate-200 w-full max-w-md overflow-hidden flex flex-col">
        {/* Header */}
        <div className="px-6 py-4 border-b border-slate-100 flex items-center justify-between bg-slate-50/50">
          <div className="flex items-center gap-3">
            <div className="p-2 rounded-xl bg-indigo-100/70 text-indigo-600">
              <Layers className="w-5 h-5" />
            </div>
            <div>
              <h3 className="text-base font-bold text-slate-900">Chỉnh Khoảng Chừa</h3>
              <p className="text-xs text-slate-500">
                Provider: <span className="font-semibold text-slate-700">{provider.name}</span>
              </p>
            </div>
          </div>
          <button
            onClick={onClose}
            className="p-1 rounded-lg text-slate-400 hover:text-slate-600 hover:bg-slate-100 transition-colors cursor-pointer"
          >
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Body */}
        <form onSubmit={handleSave} className="p-6 space-y-5">
          {/* Default hint */}
          {isDefault && (
            <div className="p-3 bg-slate-50 border border-slate-200 rounded-xl text-xs text-slate-600">
              Dùng mặc định hệ thống (10%, tối đa 20 GB)
            </div>
          )}

          {/* Percent field */}
          <div>
            <label className="block text-xs font-semibold text-slate-700 mb-1.5">
              Tỉ lệ khoảng chừa (%)
            </label>
            <input
              type="number"
              min={0}
              max={100}
              step="any"
              value={percentStr}
              onChange={(e) => { setPercentStr(e.target.value); setError(null); }}
              placeholder="Để trống = dùng mặc định (10%)"
              className="w-full px-3 py-2 text-xs border border-slate-200 rounded-lg focus:outline-none focus:ring-2 focus:ring-indigo-500 focus:border-transparent font-mono"
            />
          </div>

          {/* Cap bytes field */}
          <QuotaUnitInput
            label="Trần khoảng chừa"
            value={capValue}
            unit={capUnit}
            onChange={(v, u, b) => { setCapValue(v); setCapUnit(u); setCapBytes(b); setError(null); }}
            placeholder="Để trống = dùng mặc định (20 GB)"
            helperText="Để trống hoặc 0 = dùng mặc định hệ thống."
          />

          {/* Error */}
          {error && (
            <div className="flex items-start gap-2 p-3 bg-rose-50/80 border border-rose-200 rounded-xl text-xs text-rose-700">
              <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
              <span>{error}</span>
            </div>
          )}

          {/* Footer */}
          <div className="pt-2 border-t border-slate-100 flex items-center justify-end gap-2">
            <button
              type="button"
              onClick={onClose}
              disabled={isSaving}
              className="px-4 py-2 border border-slate-200 hover:bg-slate-50 text-slate-700 font-medium text-xs rounded-xl transition-colors cursor-pointer"
            >
              Hủy
            </button>
            <button
              type="submit"
              disabled={isSaving}
              className="inline-flex items-center gap-2 px-5 py-2 bg-indigo-600 hover:bg-indigo-700 text-white font-semibold text-xs rounded-xl shadow-xs transition-colors cursor-pointer disabled:opacity-50"
            >
              {isSaving ? (
                <>
                  <Loader2 className="w-3.5 h-3.5 animate-spin" />
                  <span>Đang lưu...</span>
                </>
              ) : (
                <>
                  <CheckCircle2 className="w-3.5 h-3.5" />
                  <span>Lưu</span>
                </>
              )}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
};
