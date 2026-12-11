import { useRef, useState } from 'react';
import { driveApi } from '@/features/drive/api/driveApi';
import type { DriveItem } from '@/features/drive/types';
import { useFileConflictResolver, type PreparedUploadItem } from './useFileConflictResolver';
import { DEFAULT_RETENTION_DAYS } from '@/components/upload/RetentionSelector';
import { useUploadManager } from '@/services/upload/large/UploadManagerContext';
import {
  uploadSelection,
  getUploadSelectionErrorMessage,
} from '@/services/upload/large/uploadSelection';
import type { RetentionConfirmModalBinding } from '../components/DriveUploadModals';

const LARGE_FILE_THRESHOLD_BYTES = 25 * 1024 * 1024;

async function readFileHead(file: File): Promise<Uint8Array> {
  const buffer = await file.slice(0, 65536).arrayBuffer();
  return new Uint8Array(buffer);
}

export interface UseDriveBatchUploadOptions {
  existingItems?: DriveItem[];
  targetFolderId: string | null;
  targetLabel: string;
  drive?: 'personal' | 'shared';
  departmentId?: string;
  createFolder?: (name: string, parentId: string | null) => Promise<{ id: string }>;
  onStartUpload?: (fileCount: number) => void;
  onRefreshAfterSuccess: () => Promise<void>;
  onNotify: (type: 'success' | 'error' | 'info', message: string) => void;
  onSuccessSummary?: (successCount: number, items: PreparedUploadItem[]) => void;
  formatSuccessMessage?: (successCount: number) => string;
  onResetInputs?: () => void;
}

/**
 * Hook điều phối thống nhất cho luồng upload file/thư mục của User và Department Admin:
 * kiểm tra trùng tên -> xác nhận thời hạn lưu trữ -> định tuyến cả selection qua uploadSelection
 * (giữ nguyên cây thư mục trong một package khi nằm trong giới hạn hiện hành)
 * -> cập nhật thanh tiến trình & hiển thị Toast kết quả.
 */
export function useDriveBatchUpload({
  existingItems,
  targetFolderId,
  targetLabel,
  drive = 'personal',
  departmentId,
  createFolder,
  onStartUpload,
  onRefreshAfterSuccess,
  onNotify,
  onSuccessSummary,
  formatSuccessMessage,
  onResetInputs,
}: UseDriveBatchUploadOptions) {
  const { enqueueLarge, registerRegularUpload, reportPendingCount } = useUploadManager();
  const pendingDirectoriesRef = useRef<string[]>([]);
  const [pendingUploadBatch, setPendingUploadBatch] = useState<{
    items: PreparedUploadItem[];
    directories: string[];
  } | null>(null);

  const executeUploadPreparedItems = async (
    preparedItems: PreparedUploadItem[],
    directories: string[] = [],
    retentionDays: number = DEFAULT_RETENTION_DAYS,
    applyRetentionOnReplace: boolean = false
  ) => {
    if (preparedItems.length === 0 && directories.length === 0) return;

    try {
      onStartUpload?.(preparedItems.length);
      let successCount = 0;
      let queuedCount = 0;
      const failedMessages: string[] = [];

      for (const item of preparedItems.filter(item => item.replaceFileId)) {
        if (item.replaceFileId) {
          const replaceRetentionDays = applyRetentionOnReplace ? retentionDays : undefined;
          if (item.file.size > LARGE_FILE_THRESHOLD_BYTES) {
            try {
              await enqueueLarge(item.file, {
                folderId: targetFolderId,
                drive,
                departmentId,
                replaceFileId: item.replaceFileId,
                retentionDays: replaceRetentionDays,
              });
              successCount += 1;
            } catch (err: any) {
              failedMessages.push(err?.message || 'Tải lên tệp tin thất bại.');
            }
          } else {
            const handle = registerRegularUpload(item.file);
            try {
              await driveApi.uploadFiles(
                [item.file],
                targetFolderId,
                [],
                (e) => {
                  if (e.total && e.total > 0) handle.onProgress(e.loaded, e.total);
                },
                item.replaceFileId,
                drive,
                departmentId,
                replaceRetentionDays
              );
              handle.onDone();
              successCount += 1;
            } catch (err: any) {
              handle.onError(err);
              failedMessages.push(err?.message || 'Tải lên tệp tin thất bại.');
            }
          }
        }
      }

      // Route the complete new selection once. Splitting this by file creates partial
      // folder packages and prevents the router from seeing aggregate size/count limits.
      const newItems = preparedItems.filter(item => !item.replaceFileId);
      if (newItems.length > 0 || directories.length > 0) {
        const result = await uploadSelection(
          newItems.map(item => item.file),
          directories,
          { folderId: targetFolderId, drive, departmentId, retentionDays },
          {
            uploadZip: async (files, dirs, target) => {
              const itemHandles = files.map((f) => registerRegularUpload(f));
              try {
                const res = await driveApi.uploadFiles(
                  files,
                  target.folderId,
                  dirs,
                  (e) => {
                    if (e.total && e.total > 0) {
                      const fraction = Math.max(0, Math.min(1, e.loaded / e.total));
                      itemHandles.forEach((h, index) => h.onProgress(
                        Math.round(fraction * files[index].size), files[index].size,
                      ));
                    }
                  },
                  undefined,
                  target.drive,
                  target.departmentId,
                  target.retentionDays
                );
                itemHandles.forEach((h) => h.onDone());
                return res;
              } catch (err) {
                itemHandles.forEach((h) => h.onError(err));
                throw err;
              }
            },
            enqueueLarge,
            createFolder:
              createFolder ?? ((name, parentId) => driveApi.createFolder(name, parentId, drive)),
            reportPendingCount,
            readHead: readFileHead,
          }
        );

        const uploadError = getUploadSelectionErrorMessage(result);
        const completedCount = result.items.filter(item => item.ok).length;
        if (result.queued) queuedCount += completedCount;
        else successCount += completedCount;
        if (uploadError) {
          const failures = result.items.filter(item => !item.ok);
          failedMessages.push(...(failures.length > 0
            ? failures.map(item => item.error?.message || uploadError) : [uploadError]));
        } else if (newItems.length === 0) {
          // A directory-only package is still a completed upload.
          successCount += 1;
        }
      }

      if (successCount > 0 || queuedCount > 0) {
        await onRefreshAfterSuccess();
      }

      if (failedMessages.length > 0) {
        const completedCount = successCount + queuedCount;
        const errorMsg =
          completedCount === 0
            ? failedMessages[0]
            : `Đã tải lên ${completedCount} tệp, ${failedMessages.length} tệp thất bại: ${failedMessages[0]}`;
        onNotify('error', errorMsg);
      } else if (queuedCount > 0 && successCount === 0) {
        onNotify('info', 'Tệp lớn đang được tải lên nền. Xem tiến trình tại thanh Upload.');
        onSuccessSummary?.(queuedCount, preparedItems);
      } else if (successCount > 0 || queuedCount > 0) {
        const totalOk = successCount + queuedCount;
        onNotify(
          'success',
          preparedItems.length === 0 ? 'Đã tải lên thư mục trống thành công.' : formatSuccessMessage
            ? formatSuccessMessage(totalOk)
            : `Đã tải lên thành công ${totalOk} tệp tin!`
        );
        onSuccessSummary?.(totalOk, preparedItems);
      }
    } catch (err: any) {
      onNotify('error', err?.response?.data?.error || err?.message || 'Có lỗi khi tải tệp tin lên.');
    } finally {
      onResetInputs?.();
    }
  };

  const { inspectAndResolveConflicts, conflictModalProps } = useFileConflictResolver({
    onReadyToUpload: (prepared) => {
      setPendingUploadBatch({
        items: prepared,
        directories: pendingDirectoriesRef.current,
      });
    },
    onError: (err: any) => {
      onNotify(
        'error',
        err?.response?.data?.message || err?.message || 'Không thể kiểm tra trùng tên tệp.'
      );
      pendingDirectoriesRef.current = [];
      onResetInputs?.();
    },
  });

  const handleUploadFiles = async (fileList: FileList | File[], directories: string[] = []) => {
    if (!fileList) return;
    const files = Array.from(fileList);
    if (files.length === 0 && directories.length === 0) return;
    const directoryPaths = [...directories];
    // Members of a folder are not siblings of existing top-level files. Resolving
    // conflicts by basename here can replace unrelated files or strip relative paths.
    // The server already resolves package-name collisions without changing members.
    if (directoryPaths.length > 0 || files.some(file => file.webkitRelativePath?.includes('/'))) {
      pendingDirectoriesRef.current = [];
      setPendingUploadBatch({ items: files.map(file => ({ file })), directories: directoryPaths });
      return;
    }
    pendingDirectoriesRef.current = directoryPaths;
    await inspectAndResolveConflicts(files, {
      drive,
      departmentId,
      folderId: targetFolderId,
    });
  };

  const retentionModalProps: RetentionConfirmModalBinding = {
    isOpen: pendingUploadBatch !== null,
    fileCount: pendingUploadBatch?.items.length ?? 0,
    directoryCount: pendingUploadBatch?.directories.length ?? 0,
    totalBytes: pendingUploadBatch?.items.reduce((sum, i) => sum + i.file.size, 0) ?? 0,
    fileNames: pendingUploadBatch?.items.map((i) => i.file.name) ?? [],
    replaceCount: pendingUploadBatch?.items.filter((i) => Boolean(i.replaceFileId)).length ?? 0,
    targetLabel,
    onCancel: () => {
      pendingDirectoriesRef.current = [];
      setPendingUploadBatch(null);
      onResetInputs?.();
    },
    onConfirm: (retentionDays, applyRetentionOnReplace) => {
      const batch = pendingUploadBatch;
      pendingDirectoriesRef.current = [];
      setPendingUploadBatch(null);
      if (batch) {
        void executeUploadPreparedItems(
          batch.items,
          batch.directories,
          retentionDays,
          applyRetentionOnReplace
        );
      }
    },
  };

  return {
    handleUploadFiles,
    conflictModalProps,
    retentionModalProps,
  };
}
