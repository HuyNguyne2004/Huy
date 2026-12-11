import React, { useState } from 'react';
import {
  X,
  Minus,
  ChevronUp,
  CheckCircle2,
  AlertCircle,
  FileText,
  FileSpreadsheet,
  FileImage,
  Film,
  FileArchive,
  File,
  RotateCcw,
  Play,
} from 'lucide-react';
import { useUploadManager, type UploadTask } from '@/services/upload/large/UploadManagerContext';
import { formatBytes } from '@/features/drive/api/driveApi';

/**
 * Trả về icon chuyên biệt theo định dạng đuôi tệp tin trên nền trắng sáng
 */
function getFileTypeIcon(fileName: string) {
  const ext = fileName.split('.').pop()?.toLowerCase() || '';

  if (ext === 'pdf') {
    return (
      <div className="w-8 h-8 rounded-lg bg-rose-50 border border-rose-200/80 flex items-center justify-center shrink-0">
        <FileText className="w-4 h-4 text-rose-600 fill-rose-100" />
      </div>
    );
  }

  if (['doc', 'docx', 'txt', 'rtf', 'odt'].includes(ext)) {
    return (
      <div className="w-8 h-8 rounded-lg bg-blue-50 border border-blue-200/80 flex items-center justify-center shrink-0">
        <FileText className="w-4 h-4 text-blue-600 fill-blue-100" />
      </div>
    );
  }

  if (['xls', 'xlsx', 'csv', 'ods'].includes(ext)) {
    return (
      <div className="w-8 h-8 rounded-lg bg-emerald-50 border border-emerald-200/80 flex items-center justify-center shrink-0">
        <FileSpreadsheet className="w-4 h-4 text-emerald-600 fill-emerald-100" />
      </div>
    );
  }

  if (['png', 'jpg', 'jpeg', 'gif', 'svg', 'webp', 'bmp'].includes(ext)) {
    return (
      <div className="w-8 h-8 rounded-lg bg-purple-50 border border-purple-200/80 flex items-center justify-center shrink-0">
        <FileImage className="w-4 h-4 text-purple-600 fill-purple-100" />
      </div>
    );
  }

  if (['mp4', 'mkv', 'mov', 'avi', 'wmv'].includes(ext)) {
    return (
      <div className="w-8 h-8 rounded-lg bg-rose-50 border border-rose-200/80 flex items-center justify-center shrink-0">
        <Film className="w-4 h-4 text-rose-600 fill-rose-100" />
      </div>
    );
  }

  if (['zip', 'rar', '7z', 'tar', 'gz'].includes(ext)) {
    return (
      <div className="w-8 h-8 rounded-lg bg-amber-50 border border-amber-200/80 flex items-center justify-center shrink-0">
        <FileArchive className="w-4 h-4 text-amber-600 fill-amber-100" />
      </div>
    );
  }

  return (
    <div className="w-8 h-8 rounded-lg bg-slate-100 border border-slate-200 flex items-center justify-center shrink-0">
      <File className="w-4 h-4 text-slate-600" />
    </div>
  );
}

/**
 * Vòng tròn tiến trình SVG chuẩn Google Drive với hover đổi thành nút Hủy (X)
 */
const CircularProgress: React.FC<{
  percent: number;
  onCancel: () => void;
}> = ({ percent, onCancel }) => {
  const radius = 10;
  const circumference = 2 * Math.PI * radius;
  const strokeDashoffset = circumference - (percent / 100) * circumference;

  return (
    <button
      type="button"
      onClick={onCancel}
      title="Hủy tải lên"
      className="relative w-7 h-7 flex items-center justify-center rounded-full hover:bg-slate-100 transition-colors group/circle cursor-pointer shrink-0"
    >
      <svg className="w-6 h-6 -rotate-90" viewBox="0 0 28 28">
        <circle
          cx="14"
          cy="14"
          r={radius}
          className="stroke-slate-200"
          strokeWidth="2.5"
          fill="transparent"
        />
        <circle
          cx="14"
          cy="14"
          r={radius}
          className="stroke-blue-600 transition-all duration-300"
          strokeWidth="2.5"
          fill="transparent"
          strokeDasharray={circumference}
          strokeDashoffset={strokeDashoffset}
          strokeLinecap="round"
        />
      </svg>
      {/* Khi hover vào vòng tròn, hiện dấu X hủy upload */}
      <X className="w-3.5 h-3.5 text-slate-400 group-hover/circle:text-rose-600 absolute transition-colors" />
    </button>
  );
};

/**
 * Một dòng tệp trong danh sách upload trên nền trắng sáng
 */
const UploadItemRow: React.FC<{ task: UploadTask }> = ({ task }) => {
  const { resume, cancel, dismiss } = useUploadManager();

  const percent = task.size > 0 ? Math.min(100, Math.round((task.uploaded / task.size) * 100)) : 0;
  const isUploading = task.state === 'sending' || task.state === 'preparing' || task.state === 'completing';
  const isDone = task.state === 'done';
  const isError = task.state === 'error';
  const isPaused = task.state === 'paused' || task.state === 'provider-limited';
  const isCancelled = task.state === 'cancelled';

  return (
    <div className="flex items-center justify-between gap-3 px-4 py-3 hover:bg-slate-50 transition-colors bg-white group">
      {/* Cột trái: Icon và Tên file */}
      <div className="flex items-center gap-3 min-w-0 flex-1">
        {getFileTypeIcon(task.fileName)}
        <div className="min-w-0 flex-1">
          <p
            className="text-xs font-semibold text-slate-800 truncate select-text"
            title={task.fileName}
          >
            {task.fileName}
          </p>
          <div className="text-[11px] mt-0.5 truncate">
            {isUploading && (
              <span className="text-slate-500">
                {formatBytes(task.uploaded)} / {formatBytes(task.size)} · {percent}%
                {task.bytesPerSecond > 0 && ` · ${formatBytes(task.bytesPerSecond)}/s`}
              </span>
            )}
            {isDone && (
              <span className="text-emerald-600 font-medium">
                {formatBytes(task.size)} · Đã tải lên
              </span>
            )}
            {isError && (
              <span className="text-rose-600 font-medium" title={task.error?.message}>
                {task.error?.message || 'Tải lên thất bại'}
              </span>
            )}
            {isPaused && (
              <span className="text-amber-600 font-medium">
                {formatBytes(task.uploaded)} · Đã tạm dừng
              </span>
            )}
            {isCancelled && (
              <span className="text-slate-400">
                {formatBytes(task.uploaded)} · Đã huỷ
              </span>
            )}
          </div>
        </div>
      </div>

      {/* Cột phải: Trạng thái & Nút thao tác */}
      <div className="flex items-center gap-1.5 shrink-0">
        {isUploading && (
          <CircularProgress percent={percent} onCancel={() => void cancel(task.id)} />
        )}

        {isDone && (
          <div className="w-7 h-7 flex items-center justify-center text-emerald-500">
            <CheckCircle2 className="w-5 h-5 fill-emerald-50" />
          </div>
        )}

        {isError && (
          <div className="flex items-center gap-1">
            <div className="w-7 h-7 flex items-center justify-center text-rose-500" title={task.error?.message}>
              <AlertCircle className="w-5 h-5" />
            </div>
            <button
              type="button"
              onClick={() => void resume(task.id)}
              title="Thử lại"
              className="p-1 rounded-md text-slate-400 hover:text-slate-600 hover:bg-slate-100 transition-colors"
            >
              <RotateCcw className="w-3.5 h-3.5" />
            </button>
            <button
              type="button"
              onClick={() => dismiss(task.id)}
              title="Đóng"
              className="p-1 rounded-md text-slate-400 hover:text-slate-600 hover:bg-slate-100 transition-colors"
            >
              <X className="w-3.5 h-3.5" />
            </button>
          </div>
        )}

        {isPaused && (
          <div className="flex items-center gap-1">
            <button
              type="button"
              onClick={() => void resume(task.id)}
              title="Tiếp tục"
              className="p-1.5 rounded-full text-blue-600 hover:bg-blue-50 transition-colors"
            >
              <Play className="w-4 h-4 fill-current" />
            </button>
            <button
              type="button"
              onClick={() => void cancel(task.id)}
              title="Huỷ"
              className="p-1.5 rounded-full text-slate-400 hover:text-rose-600 hover:bg-slate-100 transition-colors"
            >
              <X className="w-4 h-4" />
            </button>
          </div>
        )}

        {isCancelled && (
          <button
            type="button"
            onClick={() => dismiss(task.id)}
            title="Xoá dòng"
            className="p-1.5 rounded-md text-slate-400 hover:text-slate-600 hover:bg-slate-100 transition-colors"
          >
            <X className="w-4 h-4" />
          </button>
        )}
      </div>
    </div>
  );
};

/**
 * GoogleDriveUploadWidget — Floating Upload Manager chuẩn Google Drive (Giao diện Trắng Sáng)
 */
export const GoogleDriveUploadWidget: React.FC = () => {
  const { tasks, dismissAll } = useUploadManager();
  const [isMinimized, setIsMinimized] = useState<boolean>(false);

  if (tasks.length === 0) return null;

  const activeTasks = tasks.filter(
    (t) => t.state === 'sending' || t.state === 'preparing' || t.state === 'completing'
  );
  const completedTasks = tasks.filter((t) => t.state === 'done');
  const errorTasks = tasks.filter((t) => t.state === 'error');
  const isAllDone = activeTasks.length === 0 && completedTasks.length > 0;

  // Tính tổng % tiến trình tổng thể
  const totalBytes = tasks.reduce((acc, t) => acc + (t.size || 0), 0);
  const uploadedBytes = tasks.reduce((acc, t) => acc + (t.uploaded || 0), 0);
  const overallPercent = totalBytes > 0 ? Math.min(100, Math.round((uploadedBytes / totalBytes) * 100)) : 0;

  // Header Title
  let title = `Đang tải lên ${activeTasks.length} mục`;
  if (isAllDone) {
    title = `Đã tải lên ${completedTasks.length} mục hoàn tất`;
  } else if (activeTasks.length === 0 && errorTasks.length > 0) {
    title = `${errorTasks.length} mục tải lên thất bại`;
  }

  // Chế độ thu nhỏ (Collapsed / Minimized - Nền trắng sáng)
  if (isMinimized) {
    return (
      <div className="fixed bottom-4 right-6 z-50 animate-in slide-in-from-bottom-2 duration-200">
        <div className="w-80 bg-white text-slate-800 rounded-2xl shadow-2xl px-4 py-3 flex items-center justify-between border border-slate-200/90 select-none">
          <div
            className="flex items-center gap-2.5 min-w-0 flex-1 cursor-pointer"
            onClick={() => setIsMinimized(false)}
          >
            {isAllDone ? (
              <CheckCircle2 className="w-5 h-5 text-emerald-500 shrink-0" />
            ) : (
              <div className="w-4 h-4 rounded-full border-2 border-blue-600 border-t-transparent animate-spin shrink-0" />
            )}
            <p className="text-xs font-semibold text-slate-800 truncate">
              {title} {!isAllDone && `(${overallPercent}%)`}
            </p>
          </div>

          <div className="flex items-center gap-1 shrink-0 ml-2">
            <button
              type="button"
              onClick={() => setIsMinimized(false)}
              className="p-1 rounded-lg text-slate-400 hover:text-slate-700 hover:bg-slate-100 transition-colors cursor-pointer"
              title="Mở rộng"
            >
              <ChevronUp className="w-4 h-4" />
            </button>
            <button
              type="button"
              onClick={dismissAll}
              className="p-1 rounded-lg text-slate-400 hover:text-slate-700 hover:bg-slate-100 transition-colors cursor-pointer"
              title="Đóng"
            >
              <X className="w-4 h-4" />
            </button>
          </div>
        </div>
      </div>
    );
  }

  // Chế độ mở rộng (Expanded - Nền trắng sáng tinh tế)
  return (
    <div className="fixed bottom-4 right-6 z-50 animate-in slide-in-from-bottom-2 duration-200 select-none">
      <div className="w-[380px] max-w-[calc(100vw-32px)] bg-white rounded-2xl shadow-2xl border border-slate-200/90 flex flex-col overflow-hidden">
        {/* Header Bar - Nền trắng sáng với chữ đen đậm */}
        <div className="bg-white px-4 py-3 flex items-center justify-between border-b border-slate-100">
          <div className="flex items-center gap-2 min-w-0 flex-1">
            {isAllDone ? (
              <CheckCircle2 className="w-4 h-4 text-emerald-500 shrink-0" />
            ) : errorTasks.length > 0 && activeTasks.length === 0 ? (
              <AlertCircle className="w-4 h-4 text-rose-500 shrink-0" />
            ) : null}
            <span className="text-xs font-bold text-slate-800 truncate">{title}</span>
          </div>

          <div className="flex items-center gap-1 shrink-0 ml-2">
            <button
              type="button"
              onClick={() => setIsMinimized(true)}
              className="p-1 rounded-lg text-slate-400 hover:text-slate-700 hover:bg-slate-100 transition-colors cursor-pointer"
              title="Thu nhỏ"
            >
              <Minus className="w-4 h-4" />
            </button>
            <button
              type="button"
              onClick={dismissAll}
              className="p-1 rounded-lg text-slate-400 hover:text-slate-700 hover:bg-slate-100 transition-colors cursor-pointer"
              title="Đóng"
            >
              <X className="w-4 h-4" />
            </button>
          </div>
        </div>

        {/* Linear Overall Progress Bar (chỉ hiện khi đang upload) */}
        {!isAllDone && activeTasks.length > 0 && (
          <div className="w-full h-1 bg-slate-100 overflow-hidden">
            <div
              className="bg-blue-600 h-full transition-all duration-300 rounded-r-full"
              style={{ width: `${overallPercent}%` }}
            />
          </div>
        )}

        {/* Danh sách các tệp tin */}
        <div className="max-h-[300px] overflow-y-auto divide-y divide-slate-100 bg-white">
          {tasks.map((task) => (
            <UploadItemRow key={task.id} task={task} />
          ))}
        </div>
      </div>
    </div>
  );
};
