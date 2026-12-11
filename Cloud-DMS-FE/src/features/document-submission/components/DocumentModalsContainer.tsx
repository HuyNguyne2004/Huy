import React from 'react';
import { DocumentSubmissionModal } from './DocumentSubmissionModal';
import { DocumentDetailsModal } from './DocumentDetailsModal';
import { ReplaceDocumentFileModal } from './ReplaceDocumentFileModal';
import { EditDocumentMetadataModal } from './EditDocumentMetadataModal';
import { ExtendRetentionModal } from './ExtendRetentionModal';
import { VersionHistoryModal } from './VersionHistoryModal';
import { DocumentDetailsDto } from '../types/document.types';

export interface DocumentModalsContainerProps {
  parentFolderId?: string | null;
  drive?: 'personal' | 'shared';
  departmentId?: string | null;
  isSubmissionOpen: boolean;
  closeSubmission: () => void;
  detailsFileId: string | null;
  closeDetails: () => void;
  openReplace: (fileId: string, fileName: string) => void;
  openEdit: (target: string | DocumentDetailsDto) => void;
  openExtend: (target: string | DocumentDetailsDto) => void;
  openVersionHistory?: (fileId: string, fileName: string) => void;
  replaceState: {
    isOpen: boolean;
    fileId: string | null;
    fileName: string;
  };
  closeReplace: () => void;
  editState: {
    isOpen: boolean;
    details: DocumentDetailsDto | null;
    fileId?: string | null;
  };
  closeEdit: () => void;
  extendState: {
    isOpen: boolean;
    details: DocumentDetailsDto | null;
    fileId?: string | null;
  };
  closeExtend: () => void;
  versionHistoryState?: {
    isOpen: boolean;
    fileId: string | null;
    fileName: string;
  };
  closeVersionHistory?: () => void;
  onSuccess: (message?: string) => void;
}

export const DocumentModalsContainer: React.FC<DocumentModalsContainerProps> = ({
  parentFolderId,
  drive = 'personal',
  departmentId,
  isSubmissionOpen,
  closeSubmission,
  detailsFileId,
  closeDetails,
  openReplace,
  openEdit,
  openExtend,
  openVersionHistory,
  replaceState,
  closeReplace,
  editState,
  closeEdit,
  extendState,
  closeExtend,
  versionHistoryState,
  closeVersionHistory,
  onSuccess,
}) => {
  return (
    <>
      {/* 1. Modal Nộp tài liệu 1 bước */}
      <DocumentSubmissionModal
        isOpen={isSubmissionOpen}
        onClose={closeSubmission}
        parentFolderId={parentFolderId}
        drive={drive}
        departmentId={departmentId}
        onSuccess={() => onSuccess('Tạo hồ sơ tài liệu thành công!')}
      />

      {/* 2. Modal Chi tiết thông tin tệp */}
      <DocumentDetailsModal
        isOpen={Boolean(detailsFileId)}
        fileId={detailsFileId}
        onClose={closeDetails}
        onOpenReplaceModal={openReplace}
        onOpenEditModal={openEdit}
        onOpenExtendModal={openExtend}
        onOpenVersionHistoryModal={openVersionHistory}
      />

      {/* 3. Modal Thay thế tệp mới */}
      <ReplaceDocumentFileModal
        isOpen={replaceState.isOpen}
        fileId={replaceState.fileId}
        currentFileName={replaceState.fileName}
        onClose={closeReplace}
        onSuccess={() => onSuccess('Đã thay thế tệp đính kèm thành công!')}
      />

      {/* 4. Modal Sửa thông tin tệp */}
      <EditDocumentMetadataModal
        isOpen={editState.isOpen}
        details={editState.details}
        fileId={editState.fileId}
        onClose={closeEdit}
        onSuccess={() => onSuccess('Cập nhật thông tin tài liệu thành công!')}
      />

      {/* 5. Modal Gia hạn thời hạn lưu trữ */}
      <ExtendRetentionModal
        isOpen={extendState.isOpen}
        details={extendState.details}
        fileId={extendState.fileId}
        onClose={closeExtend}
        onSuccess={() => onSuccess('Gia hạn thời hạn lưu trữ thành công!')}
      />

      {/* 6. Modal Lịch sử phiên bản tệp */}
      {versionHistoryState && closeVersionHistory && (
        <VersionHistoryModal
          isOpen={versionHistoryState.isOpen}
          fileId={versionHistoryState.fileId}
          fileName={versionHistoryState.fileName}
          onClose={closeVersionHistory}
          onSuccess={onSuccess}
        />
      )}
    </>
  );
};

