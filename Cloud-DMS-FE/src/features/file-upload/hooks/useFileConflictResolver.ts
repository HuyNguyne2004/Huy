import { useState, useCallback } from 'react';
import { driveApi } from '@/features/drive/api/driveApi';
import {
  ConflictingFileItem,
  ConflictResolutionChoice,
} from '@/components/upload/FileConflictModal';

export interface PreparedUploadItem {
  file: File;
  replaceFileId?: string;
}

export interface FileConflictCheckTarget {
  drive?: 'personal' | 'shared';
  departmentId?: string | null;
  folderId?: string | null;
}

export interface UseFileConflictResolverOptions {
  onReadyToUpload: (items: PreparedUploadItem[]) => void;
  onError?: (error: unknown) => void;
}

export function useFileConflictResolver({
  onReadyToUpload,
  onError,
}: UseFileConflictResolverOptions) {
  const [conflictQueue, setConflictQueue] = useState<ConflictingFileItem[]>([]);
  const [nonConflictingItems, setNonConflictingItems] = useState<PreparedUploadItem[]>([]);
  const [resolvedItems, setResolvedItems] = useState<PreparedUploadItem[]>([]);
  const [isModalOpen, setIsModalOpen] = useState(false);
  const [isCheckingConflicts, setIsCheckingConflicts] = useState(false);

  /**
   * Kiểm tra xung đột tên tệp trực tiếp qua Backend (Single Source of Truth) trước khi upload.
   */
  const inspectAndResolveConflicts = useCallback(
    async (
      incomingFiles: FileList | File[],
      target: FileConflictCheckTarget = {}
    ): Promise<boolean> => {
      const filesArray = Array.from(incomingFiles);
      if (filesArray.length === 0) return false;

      setIsCheckingConflicts(true);
      try {
        const beConflicts = await driveApi.checkFileConflicts({
          drive: target.drive ?? 'personal',
          departmentId: target.departmentId ?? null,
          folderId: target.folderId ?? null,
          fileNames: filesArray.map((f) => f.name),
        });

        const conflictsByOriginalName = new Map<string, typeof beConflicts>();
        for (const item of beConflicts) {
          const list = conflictsByOriginalName.get(item.originalFileName) ?? [];
          list.push(item);
          conflictsByOriginalName.set(item.originalFileName, list);
        }

        const conflicts: ConflictingFileItem[] = [];
        const nonConflicts: PreparedUploadItem[] = [];

        for (const file of filesArray) {
          const queue = conflictsByOriginalName.get(file.name);
          const match = queue && queue.length > 0 ? queue.shift() : undefined;

          if (match) {
            conflicts.push({
              file,
              existingItem: {
                id: match.existingFileId,
                name: match.existingFileName,
                sizeBytes: match.sizeBytes,
                updatedAt: match.updatedAt,
                documentVersion: match.documentVersion,
              },
              suggestedKeepBothName: match.suggestedKeepBothName,
            });
          } else {
            nonConflicts.push({ file });
          }
        }

        if (conflicts.length === 0) {
          onReadyToUpload(nonConflicts);
          return false;
        }

        setConflictQueue(conflicts);
        setNonConflictingItems(nonConflicts);
        setResolvedItems([]);
        setIsModalOpen(true);
        return true;
      } catch (err) {
        if (onError) {
          onError(err);
          return false;
        }
        throw err;
      } finally {
        setIsCheckingConflicts(false);
      }
    },
    [onReadyToUpload, onError]
  );

  /**
   * Xử lý khi người dùng chọn Thay thế hoặc Giữ cả hai trên Modal
   */
  const handleResolveConflict = useCallback(
    (choice: ConflictResolutionChoice, applyToAll: boolean) => {
      if (conflictQueue.length === 0) return;

      const currentItem = conflictQueue[0];
      const remainingItems = conflictQueue.slice(1);

      const resolveItem = (
        item: ConflictingFileItem,
        itemChoice: ConflictResolutionChoice
      ): PreparedUploadItem => {
        if (itemChoice === 'replace') {
          return {
            file: item.file,
            replaceFileId: item.existingItem.id,
          };
        }
        const renamedFile = new File([item.file], item.suggestedKeepBothName, {
          type: item.file.type,
          lastModified: item.file.lastModified,
        });
        return {
          file: renamedFile,
        };
      };

      if (applyToAll) {
        const allResolved = conflictQueue.map((item) => resolveItem(item, choice));
        const finalItems = [...nonConflictingItems, ...resolvedItems, ...allResolved];

        setConflictQueue([]);
        setIsModalOpen(false);
        onReadyToUpload(finalItems);
      } else {
        const newResolved = [...resolvedItems, resolveItem(currentItem, choice)];

        if (remainingItems.length > 0) {
          setResolvedItems(newResolved);
          setConflictQueue(remainingItems);
        } else {
          const finalItems = [...nonConflictingItems, ...newResolved];
          setConflictQueue([]);
          setIsModalOpen(false);
          onReadyToUpload(finalItems);
        }
      }
    },
    [conflictQueue, nonConflictingItems, resolvedItems, onReadyToUpload]
  );

  /**
   * Hủy bỏ quá trình upload khi gặp xung đột
   */
  const handleCancelConflict = useCallback(() => {
    setIsModalOpen(false);
    setConflictQueue([]);
    setNonConflictingItems([]);
    setResolvedItems([]);
  }, []);

  return {
    inspectAndResolveConflicts,
    isCheckingConflicts,
    conflictModalProps: {
      isOpen: isModalOpen,
      conflictingItem: conflictQueue[0] || null,
      totalConflictsRemaining: conflictQueue.length,
      onResolve: handleResolveConflict,
      onCancel: handleCancelConflict,
    },
  };
}
