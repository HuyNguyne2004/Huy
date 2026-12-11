import React, { useState, useEffect, useCallback } from 'react';
import {
  History,
  X,
  RotateCcw,
  Download,
  CheckCircle2,
  AlertCircle,
  Clock,
  HardDrive,
  FileCode,
  Loader2,
  ShieldAlert,
} from 'lucide-react';
import { driveApi, FileVersionDto } from '@/features/drive/api/driveApi';
import { formatFriendlyFileSize } from '@/utils/fileNameUtils';

export interface VersionHistoryModalProps {
  isOpen: boolean;
  fileId: string | null;
  fileName: string;
  onClose: () => void;
  onSuccess: (message?: string) => void;
}

export const VersionHistoryModal: React.FC<VersionHistoryModalProps> = ({
  isOpen,
  fileId,
  fileName,
  onClose,
  onSuccess,
}) => {
  const [loading, setLoading] = useState(false);
  const [versions, setVersions] = useState<FileVersionDto[]>([]);
  const [error, setError] = useState<string | null>(null);

  const [confirmVersion, setConfirmVersion] = useState<FileVersionDto | null>(null);
  const [rollingBack, setRollingBack] = useState(false);
  const [downloadingVersion, setDownloadingVersion] = useState<number | null>(null);

  const fetchVersions = useCallback(async () => {
    if (!fileId) return;
    setLoading(true);
    setError(null);
    try {
      const data = await driveApi.getFileVersions(fileId);
      setVersions(data);
    } catch (err: any) {
      setError(err?.response?.data?.message || err?.message || 'Không thể tải lịch sử phiên bản của tệp tin.');
    } finally {
      setLoading(false);
    }
  }, [fileId]);

  useEffect(() => {
    if (isOpen && fileId) {
      fetchVersions();
      setConfirmVersion(null);
    } else {
      setVersions([]);
      setError(null);
      setConfirmVersion(null);
    }
  }, [isOpen, fileId, fetchVersions]);

  const handleDownload = async (v: FileVersionDto) => {
    if (!fileId) return;
    setDownloadingVersion(v.documentVersion);
    try {
      const ext = fileName.includes('.') ? '.' + fileName.split('.').pop() : '';
      const base = fileName.includes('.') ? fileName.substring(0, fileName.lastIndexOf('.')) : fileName;
      const downloadName = v.isCurrentVersion ? fileName : `${base}_v${v.documentVersion}${ext}`;
      await driveApi.downloadFileVersion(fileId, v.documentVersion, downloadName);
    } catch (err: any) {
      alert(err?.response?.data?.message || err?.message || 'Tải xuống phiên bản thất bại.');
    } finally {
      setDownloadingVersion(null);
    }
  };

  const handleExecuteRollback = async () => {
    if (!fileId || !confirmVersion) return;
    setRollingBack(true);
    try {
      await driveApi.rollbackFileVersion(fileId, confirmVersion.documentVersion);
      onSuccess(`Đã khôi phục tệp '${fileName}' về nội dung phiên bản v${confirmVersion.documentVersion} thành công!`);
      onClose();
    } catch (err: any) {
      alert(err?.response?.data?.message || err?.message || 'Khôi phục phiên bản thất bại.');
      setConfirmVersion(null);
    } finally {
      setRollingBack(false);
    }
  };

  if (!isOpen) return null;

  return (
    <div className="fixed inset-0 z-[9999] flex items-center justify-center p-4 bg-slate-900/60 backdrop-blur-sm animate-in fade-in duration-200">
      <div
        className="relative w-full max-w-2xl bg-white dark:bg-slate-900 rounded-2xl shadow-2xl border border-slate-200 dark:border-slate-800 overflow-hidden flex flex-col max-h-[85vh] animate-in zoom-in-95 duration-150"
        onClick={(e) => e.stopPropagation()}
      >
        {/* Header */}
        <div className="flex items-center justify-between px-6 py-4 border-b border-slate-100 dark:border-slate-800 bg-slate-50/50 dark:bg-slate-800/50">
          <div className="flex items-center gap-3 min-w-0">
            <div className="p-2.5 rounded-xl bg-indigo-50 dark:bg-indigo-950/40 text-indigo-600 dark:text-indigo-400 shrink-0">
              <History className="w-5 h-5" />
            </div>
            <div className="min-w-0">
              <h2 className="text-base font-semibold text-slate-800 dark:text-slate-100 truncate">
                Lịch sử phiên bản
              </h2>
              <p className="text-xs text-slate-500 dark:text-slate-400 truncate max-w-md" title={fileName}>
                {fileName}
              </p>
            </div>
          </div>
          <button
            type="button"
            onClick={onClose}
            className="p-1.5 rounded-lg text-slate-400 hover:text-slate-600 dark:hover:text-slate-300 hover:bg-slate-100 dark:hover:bg-slate-800 transition-colors"
          >
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Content Body */}
        <div className="p-6 overflow-y-auto flex-1 space-y-4">
          {loading && (
            <div className="flex flex-col items-center justify-center py-12 text-slate-400">
              <Loader2 className="w-8 h-8 animate-spin text-indigo-500 mb-3" />
              <p className="text-xs font-medium">Đang tải danh sách các phiên bản...</p>
            </div>
          )}

          {error && (
            <div className="p-4 rounded-xl bg-rose-50 dark:bg-rose-950/30 border border-rose-200 dark:border-rose-900 text-rose-700 dark:text-rose-400 flex items-start gap-3 text-xs">
              <AlertCircle className="w-5 h-5 shrink-0 mt-0.5" />
              <div>
                <p className="font-semibold">Lỗi tải phiên bản</p>
                <p className="mt-1">{error}</p>
                <button
                  type="button"
                  onClick={fetchVersions}
                  className="mt-2 text-indigo-600 dark:text-indigo-400 hover:underline font-medium"
                >
                  Thử lại
                </button>
              </div>
            </div>
          )}

          {!loading && !error && versions.length === 0 && (
            <div className="text-center py-12 text-slate-400 text-xs">
              <History className="w-10 h-10 mx-auto text-slate-300 dark:text-slate-700 mb-2" />
              <p>Chưa có phiên bản nào được ghi nhận cho tệp tin này.</p>
            </div>
          )}

          {!loading && !error && versions.length > 0 && (
            <div className="relative pl-6 space-y-6 before:absolute before:left-2.5 before:top-3 before:bottom-3 before:w-0.5 before:bg-slate-200 dark:before:bg-slate-800">
              {versions.map((v) => {
                const isDeleted = Boolean(v.physicalStorageDeletedAt);
                const isCurrent = v.isCurrentVersion;
                const dateFormatted = new Date(v.createdAt).toLocaleString('vi-VN', {
                  day: '2-digit',
                  month: '2-digit',
                  year: 'numeric',
                  hour: '2-digit',
                  minute: '2-digit',
                });

                return (
                  <div key={v.id || v.documentVersion} className="relative group">
                    {/* Timeline Dot */}
                    <div
                      className={`absolute -left-[1.85rem] top-1.5 w-4 h-4 rounded-full border-2 transition-transform group-hover:scale-125 ${
                        isCurrent
                          ? 'border-indigo-600 bg-indigo-600 ring-4 ring-indigo-100 dark:ring-indigo-950/60'
                          : isDeleted
                          ? 'border-slate-300 dark:border-slate-700 bg-slate-200 dark:bg-slate-800'
                          : 'border-emerald-500 bg-white dark:bg-slate-900'
                      }`}
                    />

                    {/* Version Card */}
                    <div
                      className={`p-4 rounded-xl border transition-all ${
                        isCurrent
                          ? 'bg-indigo-50/40 dark:bg-indigo-950/20 border-indigo-200 dark:border-indigo-900/60 shadow-sm'
                          : 'bg-white dark:bg-slate-800/40 border-slate-200/80 dark:border-slate-800 hover:border-slate-300 dark:hover:border-slate-700'
                      }`}
                    >
                      <div className="flex items-start justify-between gap-4">
                        <div className="space-y-1.5 min-w-0">
                          {/* Title & Badges */}
                          <div className="flex items-center gap-2 flex-wrap">
                            <span className="font-bold text-sm text-slate-800 dark:text-slate-100">
                              Phiên bản v{v.documentVersion}
                            </span>

                            {isCurrent && (
                              <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full text-[11px] font-medium bg-indigo-100 dark:bg-indigo-950 text-indigo-700 dark:text-indigo-300 border border-indigo-200 dark:border-indigo-800">
                                <CheckCircle2 className="w-3 h-3" />
                                Bản hiện tại
                              </span>
                            )}

                            {v.canRollback && (
                              <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full text-[11px] font-medium bg-emerald-50 dark:bg-emerald-950/40 text-emerald-700 dark:text-emerald-400 border border-emerald-200/60 dark:border-emerald-800">
                                Có thể khôi phục
                              </span>
                            )}

                            {isDeleted && (
                              <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full text-[11px] font-medium bg-slate-100 dark:bg-slate-800 text-slate-500 dark:text-slate-400 border border-slate-200 dark:border-slate-700">
                                Đã giải phóng vật lý (sau 60p)
                              </span>
                            )}
                          </div>

                          {/* Meta Details */}
                          <div className="flex items-center gap-4 text-xs text-slate-500 dark:text-slate-400 flex-wrap pt-0.5">
                            <span className="flex items-center gap-1">
                              <HardDrive className="w-3.5 h-3.5 text-slate-400" />
                              {formatFriendlyFileSize(v.sizeBytes)}
                            </span>
                            <span className="flex items-center gap-1">
                              <Clock className="w-3.5 h-3.5 text-slate-400" />
                              {dateFormatted}
                            </span>
                            {v.hash && (
                              <span
                                className="flex items-center gap-1 font-mono text-[11px] text-slate-400"
                                title={`Checksum SHA256: ${v.hash}`}
                              >
                                <FileCode className="w-3.5 h-3.5" />
                                {v.hash.substring(0, 10)}…
                              </span>
                            )}
                          </div>
                        </div>

                        {/* Action Buttons */}
                        <div className="flex items-center gap-2 shrink-0">
                          {/* Nút Tải xuống phiên bản */}
                          <button
                            type="button"
                            disabled={isDeleted || downloadingVersion === v.documentVersion}
                            onClick={() => handleDownload(v)}
                            className="p-2 rounded-lg text-slate-600 dark:text-slate-300 hover:text-indigo-600 dark:hover:text-indigo-400 hover:bg-slate-100 dark:hover:bg-slate-700/60 border border-slate-200 dark:border-slate-700 transition-colors disabled:opacity-40 disabled:cursor-not-allowed cursor-pointer"
                            title={
                              isDeleted
                                ? 'Bản lưu trữ đã được giải phóng khỏi Cloud Storage'
                                : 'Tải xuống nội dung phiên bản này'
                            }
                          >
                            {downloadingVersion === v.documentVersion ? (
                              <Loader2 className="w-4 h-4 animate-spin text-indigo-500" />
                            ) : (
                              <Download className="w-4 h-4" />
                            )}
                          </button>

                          {/* Nút Khôi phục (Rollback) - Chỉ hiện khi canRollback & isOwner */}
                          {v.canRollback && v.isOwner && (
                            <button
                              type="button"
                              onClick={() => setConfirmVersion(v)}
                              className="px-2.5 py-1.5 rounded-lg text-xs font-medium text-emerald-700 dark:text-emerald-300 bg-emerald-50 dark:bg-emerald-950/40 hover:bg-emerald-100 dark:hover:bg-emerald-900/60 border border-emerald-200 dark:border-emerald-800 transition-colors flex items-center gap-1.5 cursor-pointer shadow-xs"
                              title="Khôi phục tệp về phiên bản này"
                            >
                              <RotateCcw className="w-3.5 h-3.5" />
                              <span>Khôi phục</span>
                            </button>
                          )}
                        </div>
                      </div>
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>

        {/* Modal Xác nhận Rollback (Inline Dialog) */}
        {confirmVersion && (
          <div className="p-4 bg-amber-50 dark:bg-amber-950/40 border-t border-amber-200 dark:border-amber-900/60 flex items-start justify-between gap-4 text-xs animate-in slide-in-from-bottom-2 duration-150">
            <div className="flex items-start gap-2.5">
              <ShieldAlert className="w-5 h-5 text-amber-600 dark:text-amber-400 shrink-0 mt-0.5" />
              <div>
                <p className="font-semibold text-amber-900 dark:text-amber-200">
                  Xác nhận khôi phục về phiên bản v{confirmVersion.documentVersion}?
                </p>
                <p className="text-amber-700 dark:text-amber-300 mt-0.5">
                  Nội dung tệp sẽ được chuyển về bản v{confirmVersion.documentVersion}. Hệ thống sẽ tăng phiên bản lên v{versions[0]?.documentVersion ? versions[0].documentVersion + 1 : 2} một cách an toàn mà không làm mất lịch sử các phiên bản cũ.
                </p>
              </div>
            </div>
            <div className="flex items-center gap-2 shrink-0">
              <button
                type="button"
                disabled={rollingBack}
                onClick={() => setConfirmVersion(null)}
                className="px-3 py-1.5 rounded-lg border border-slate-300 dark:border-slate-700 font-medium text-slate-700 dark:text-slate-300 hover:bg-white dark:hover:bg-slate-800 transition-colors cursor-pointer"
              >
                Hủy
              </button>
              <button
                type="button"
                disabled={rollingBack}
                onClick={handleExecuteRollback}
                className="px-3 py-1.5 rounded-lg bg-emerald-600 hover:bg-emerald-700 text-white font-medium flex items-center gap-1.5 transition-colors cursor-pointer shadow-xs disabled:opacity-50"
              >
                {rollingBack && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
                <span>Đồng ý khôi phục</span>
              </button>
            </div>
          </div>
        )}

        {/* Footer */}
        <div className="flex items-center justify-between px-6 py-3.5 border-t border-slate-100 dark:border-slate-800 bg-slate-50/50 dark:bg-slate-800/30 text-xs text-slate-500 dark:text-slate-400">
          <span>* Các phiên bản cũ trên Cloud Storage được giữ lại trong 60 phút để khôi phục nhanh.</span>
          <button
            type="button"
            onClick={onClose}
            className="px-4 py-1.5 rounded-lg bg-slate-200 dark:bg-slate-700 hover:bg-slate-300 dark:hover:bg-slate-600 text-slate-700 dark:text-slate-200 font-medium transition-colors cursor-pointer"
          >
            Đóng
          </button>
        </div>
      </div>
    </div>
  );
};
