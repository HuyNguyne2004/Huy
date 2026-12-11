/**
 * Mục "Upload đang dở" — hiển thị các phiên upload file lớn còn treo trên
 * server (chưa hoàn tất, chưa hết hạn), cho phép tiếp tục bằng cách chọn lại
 * file, hoặc huỷ phiên.
 */
import React, { useRef, useState } from 'react';
import { useUploadManager } from '@/services/upload/large/UploadManagerContext';
import { formatBytes } from '@/features/drive/api/driveApi';
import { abortSession, type UploadSessionStatus } from '@/services/upload/large/largeUploadApi';

function earlierExpiry(session: UploadSessionStatus): string {
  const idle = session.expiresAt ? new Date(session.expiresAt).getTime() : Infinity;
  const abs = session.absoluteExpiresAt ? new Date(session.absoluteExpiresAt).getTime() : Infinity;
  const earliest = Math.min(idle, abs);
  if (!Number.isFinite(earliest)) return '--';
  return new Date(earliest).toLocaleString('vi-VN');
}

const PendingRow: React.FC<{ session: UploadSessionStatus }> = ({ session }) => {
  const { resumeWithFile, refreshPending } = useUploadManager();
  const [message, setMessage] = useState<string | null>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const percent =
    session.sizeBytes > 0 ? Math.min(100, Math.round((session.receivedBytes / session.sizeBytes) * 100)) : 0;

  const handlePickFile = () => inputRef.current?.click();

  const handleFileChosen = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    e.target.value = '';
    if (!file) return;
    setMessage(null);
    try {
      await resumeWithFile(session.sessionId, file);
    } catch (err) {
      setMessage(err instanceof Error ? err.message : 'Không thể tiếp tục upload');
    }
  };

  const handleCancel = async () => {
    try {
      await abortSession(session.sessionId);
    } finally {
      void refreshPending();
    }
  };

  return (
    <div className="px-3 py-2 border-b border-slate-100 last:border-b-0">
      <div className="flex justify-between text-sm font-medium text-slate-800">
        <span className="truncate max-w-[200px]">{session.fileName}</span>
        <span className="text-slate-500 shrink-0 ml-2">{formatBytes(session.sizeBytes)}</span>
      </div>
      <div className="text-xs text-slate-500 mt-0.5">
        {percent}% · Hạn chót: {earlierExpiry(session)}
      </div>
      {message && <div className="text-xs text-rose-600 mt-0.5">{message}</div>}
      <div className="flex gap-2 mt-1.5">
        <button type="button" onClick={handlePickFile}
          className="text-xs text-indigo-600 hover:text-indigo-800 cursor-pointer">
          Tiếp tục (chọn lại file)
        </button>
        <button type="button" onClick={() => void handleCancel()}
          className="text-xs text-slate-400 hover:text-rose-600 cursor-pointer">
          Huỷ
        </button>
      </div>
      <input ref={inputRef} type="file" className="hidden" onChange={(e) => void handleFileChosen(e)} />
    </div>
  );
};

export const PendingUploadsSection: React.FC = () => {
  const { pendingRemote } = useUploadManager();
  if (pendingRemote.length === 0) return null;

  return (
    <div className="mb-4 border border-slate-200 dark:border-slate-700 rounded-xl bg-slate-50 dark:bg-slate-800/50">
      <div className="px-3 py-2 text-sm font-semibold text-slate-700 dark:text-slate-200 border-b border-slate-100 dark:border-slate-700">
        Upload đang dở ({pendingRemote.length})
      </div>
      {pendingRemote.map((session) => (
        <PendingRow key={session.sessionId} session={session} />
      ))}
    </div>
  );
};
