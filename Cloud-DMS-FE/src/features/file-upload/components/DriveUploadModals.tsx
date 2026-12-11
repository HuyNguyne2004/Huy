import React from 'react';
import { FileConflictModal } from '@/components/upload/FileConflictModal';
import { UploadRetentionConfirmModal } from '@/components/upload/UploadRetentionConfirmModal';
import type { FileConflictModalProps } from '@/components/upload/FileConflictModal';

export interface RetentionConfirmModalBinding {
  isOpen: boolean;
  fileCount: number;
  directoryCount: number;
  totalBytes: number;
  fileNames: string[];
  replaceCount: number;
  targetLabel: string;
  onCancel: () => void;
  onConfirm: (retentionDays: number, applyRetentionOnReplace: boolean) => void;
}

interface DriveUploadModalsProps {
  conflictModalProps: FileConflictModalProps;
  retentionModalProps: RetentionConfirmModalBinding;
}

/**
 * Bộ modal xác nhận trùng tên và thời hạn lưu trữ dùng chung cho mọi màn hình upload.
 */
export const DriveUploadModals: React.FC<DriveUploadModalsProps> = ({
  conflictModalProps,
  retentionModalProps,
}) => (
  <>
    <FileConflictModal {...conflictModalProps} />
    <UploadRetentionConfirmModal {...retentionModalProps} />
  </>
);
