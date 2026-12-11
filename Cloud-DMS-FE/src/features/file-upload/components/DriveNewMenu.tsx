import React, { useEffect, useRef, useState } from 'react';
import { ChevronDown, FileText, Folder, FolderPlus, Plus, UploadCloud } from 'lucide-react';

export interface DriveNewMenuProps {
  onCreateFolder: () => void;
  onOpenSubmission: () => void;
  onSelectFiles?: () => void;
  onSelectFolder?: () => void;
  showUploadActions?: boolean;
  align?: 'left' | 'right';
}

/**
 * Menu "+ Mới" dùng chung cho cả User Drive, Kho chung và Department Admin Drive.
 * Đảm bảo giao diện và hành vi tải lên đồng nhất giữa các vai trò.
 */
export const DriveNewMenu: React.FC<DriveNewMenuProps> = ({
  onCreateFolder,
  onOpenSubmission,
  onSelectFiles,
  onSelectFolder,
  showUploadActions = true,
  align = 'left',
}) => {
  const [isOpen, setIsOpen] = useState(false);
  const menuRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!isOpen) return;
    const handleClickOutside = (event: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(event.target as Node)) {
        setIsOpen(false);
      }
    };
    document.addEventListener('mousedown', handleClickOutside);
    return () => document.removeEventListener('mousedown', handleClickOutside);
  }, [isOpen]);

  const dropdownAlignClass =
    align === 'right' ? 'right-0' : 'right-0 sm:left-0 sm:right-auto';

  return (
    <div className="relative" ref={menuRef}>
      <button
        type="button"
        onClick={() => setIsOpen((prev) => !prev)}
        className="inline-flex items-center gap-2 px-4 py-2 bg-white hover:bg-slate-50 border border-slate-200 hover:border-slate-300 text-slate-800 text-xs sm:text-sm font-semibold rounded-full shadow-xs hover:shadow-sm transition-all active:scale-[0.98] cursor-pointer"
        title="Tạo mới hoặc tải lên"
        aria-expanded={isOpen}
      >
        <Plus className="w-4 h-4 text-blue-600 stroke-[2.5]" />
        <span>Mới</span>
        <ChevronDown className="w-3.5 h-3.5 text-slate-400" />
      </button>

      {isOpen && (
        <div
          className={`absolute ${dropdownAlignClass} top-full mt-2 w-56 bg-white rounded-2xl shadow-xl border border-slate-200/80 p-2 z-30 animate-in fade-in zoom-in-95`}
        >
          <button
            type="button"
            onClick={() => {
              setIsOpen(false);
              onCreateFolder();
            }}
            className="w-full flex items-center gap-3 px-3 py-2 text-xs sm:text-sm font-semibold text-slate-700 hover:bg-slate-100 rounded-xl transition-colors cursor-pointer text-left"
          >
            <FolderPlus className="w-4 h-4 text-slate-600 shrink-0" />
            <span>Thư mục mới</span>
          </button>

          <div className="h-px bg-slate-100 my-1" />

          <button
            type="button"
            onClick={() => {
              setIsOpen(false);
              onOpenSubmission();
            }}
            className="w-full flex items-center justify-between px-3 py-2 text-xs sm:text-sm font-semibold text-emerald-800 hover:bg-emerald-50 rounded-xl transition-colors cursor-pointer text-left"
            title="Nộp tài liệu kèm thông tin mô tả chuẩn hóa"
          >
            <div className="flex items-center gap-3">
              <FileText className="w-4 h-4 text-emerald-600 shrink-0" />
              <span>Nộp tài liệu</span>
            </div>

          </button>

          {showUploadActions && (
            <>
              <button
                type="button"
                onClick={() => {
                  setIsOpen(false);
                  onSelectFiles?.();
                }}
                className="w-full flex items-center gap-3 px-3 py-2 text-xs sm:text-sm font-semibold text-slate-700 hover:bg-slate-100 rounded-xl transition-colors cursor-pointer text-left"
                title="Tải tệp tin lên kho lưu trữ"
              >
                <UploadCloud className="w-4 h-4 text-blue-600 shrink-0" />
                <span>Tải tệp lên</span>
              </button>

              <button
                type="button"
                onClick={() => {
                  setIsOpen(false);
                  onSelectFolder?.();
                }}
                className="w-full flex items-center gap-3 px-3 py-2 text-xs sm:text-sm font-semibold text-slate-700 hover:bg-slate-100 rounded-xl transition-colors cursor-pointer text-left"
                title="Tải cả thư mục từ máy tính lên"
              >
                <Folder className="w-4 h-4 text-amber-500 shrink-0" />
                <span>Tải thư mục lên</span>
              </button>
            </>
          )}
        </div>
      )}
    </div>
  );
};
