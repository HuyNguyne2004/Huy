import React, { useState } from 'react';

export interface ConflictingFileItem {
  file: File;
  existingItem: {
    id: string;
    name: string;
    sizeBytes?: number;
    updatedAt?: string | Date;
    documentVersion?: number;
  };
  suggestedKeepBothName: string;
}

export type ConflictResolutionChoice = 'replace' | 'keep_both';

export interface FileConflictModalProps {
  isOpen: boolean;
  conflictingItem: ConflictingFileItem | null;
  totalConflictsRemaining: number;
  onResolve: (choice: ConflictResolutionChoice, applyToAll: boolean) => void;
  onCancel: () => void;
}

export const FileConflictModal: React.FC<FileConflictModalProps> = ({
  isOpen,
  conflictingItem,
  totalConflictsRemaining,
  onResolve,
  onCancel,
}) => {
  const [selectedChoice, setSelectedChoice] = useState<ConflictResolutionChoice>('replace');
  const [applyToAll, setApplyToAll] = useState(false);

  if (!isOpen || !conflictingItem) return null;

  const { existingItem } = conflictingItem;

  const handleConfirm = () => {
    onResolve(selectedChoice, applyToAll);
  };

  return (
    <div className="fixed inset-0 z-[60] flex items-center justify-center p-4">
      {/* Backdrop */}
      <div
        onClick={onCancel}
        className="fixed inset-0 bg-black/40 backdrop-blur-[2px] transition-opacity animate-in fade-in duration-150"
      />

      {/* Modal Window: Google Drive Material You Design */}
      <div
        className="relative w-full max-w-[480px] bg-white rounded-[28px] p-6 sm:p-7 shadow-2xl border border-slate-100 z-10 animate-in zoom-in-95 duration-150 select-none"
        onClick={(e) => e.stopPropagation()}
      >
        {/* Title */}
        <h2 className="text-[22px] font-normal text-[#1f1f1f] leading-snug mb-3.5 tracking-normal">
          Tùy chọn tải lên
        </h2>

        {/* Description: Chuẩn Google Drive */}
        <p className="text-sm text-[#444746] leading-relaxed mb-6 font-normal">
          <span className="font-semibold text-[#1f1f1f] break-all">{existingItem.name}</span> đã tồn tại ở vị trí này. Bạn có muốn thay thế tệp hiện có bằng một phiên bản mới hay giữ lại cả hai tệp? Việc thay thế tệp sẽ không làm thay đổi các cài đặt chia sẻ.
        </p>

        {/* Radio options */}
        <div className="space-y-3.5 mb-6">
          {/* Lựa chọn 1: Thay thế tệp hiện có */}
          <label
            onClick={() => setSelectedChoice('replace')}
            className="flex items-center gap-3.5 cursor-pointer group py-1"
          >
            <div className="relative flex items-center justify-center w-5 h-5 shrink-0">
              <input
                type="radio"
                name="conflictChoice"
                checked={selectedChoice === 'replace'}
                onChange={() => setSelectedChoice('replace')}
                className="sr-only"
              />
              <div
                className={`w-5 h-5 rounded-full border-2 transition-colors flex items-center justify-center ${
                  selectedChoice === 'replace'
                    ? 'border-[#0b57d0]'
                    : 'border-[#444746] group-hover:border-[#1f1f1f]'
                }`}
              >
                {selectedChoice === 'replace' && (
                  <div className="w-2.5 h-2.5 rounded-full bg-[#0b57d0]" />
                )}
              </div>
            </div>
            <span className="text-sm text-[#1f1f1f] font-normal group-hover:text-black">
              Thay thế tệp hiện có
            </span>
          </label>

          {/* Lựa chọn 2: Giữ cả hai tệp */}
          <label
            onClick={() => setSelectedChoice('keep_both')}
            className="flex items-center gap-3.5 cursor-pointer group py-1"
          >
            <div className="relative flex items-center justify-center w-5 h-5 shrink-0">
              <input
                type="radio"
                name="conflictChoice"
                checked={selectedChoice === 'keep_both'}
                onChange={() => setSelectedChoice('keep_both')}
                className="sr-only"
              />
              <div
                className={`w-5 h-5 rounded-full border-2 transition-colors flex items-center justify-center ${
                  selectedChoice === 'keep_both'
                    ? 'border-[#0b57d0]'
                    : 'border-[#444746] group-hover:border-[#1f1f1f]'
                }`}
              >
                {selectedChoice === 'keep_both' && (
                  <div className="w-2.5 h-2.5 rounded-full bg-[#0b57d0]" />
                )}
              </div>
            </div>
            <span className="text-sm text-[#1f1f1f] font-normal group-hover:text-black">
              Giữ cả hai tệp
            </span>
          </label>
        </div>

        {/* Checkbox áp dụng cho các tệp còn lại (nếu có nhiều hơn 1 conflict) */}
        {totalConflictsRemaining > 1 && (
          <div className="pt-2 pb-1 border-t border-slate-100 mb-2">
            <label className="flex items-center gap-2.5 cursor-pointer text-xs text-[#444746] hover:text-[#1f1f1f] py-1">
              <input
                type="checkbox"
                checked={applyToAll}
                onChange={(e) => setApplyToAll(e.target.checked)}
                className="w-4 h-4 rounded border-slate-300 text-[#0b57d0] focus:ring-[#0b57d0]"
              />
              <span>
                Áp dụng cho tất cả <strong>{totalConflictsRemaining}</strong> tệp trùng tên còn lại
              </span>
            </label>
          </div>
        )}

        {/* Action Buttons: Cancel (text link), Upload (Pill button) */}
        <div className="flex items-center justify-end gap-2 pt-4">
          <button
            type="button"
            onClick={onCancel}
            className="px-5 py-2.5 rounded-full text-sm font-medium text-[#0b57d0] hover:bg-blue-50/70 active:bg-blue-100 transition-colors cursor-pointer"
          >
            Hủy
          </button>
          <button
            type="button"
            onClick={handleConfirm}
            className="px-6 py-2.5 rounded-full text-sm font-medium text-white bg-[#0b57d0] hover:bg-[#0842a0] active:bg-[#063580] shadow-xs transition-colors cursor-pointer"
          >
            Tải lên
          </button>
        </div>
      </div>
    </div>
  );
};
