import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { DocumentSubmissionModal } from './DocumentSubmissionModal';

const mockCheckFileConflicts = vi.fn();
const mockUploadWithMetadata = vi.fn();

vi.mock('@/context/AuthContext', () => ({
  useAuth: () => ({ user: { id: 'user-1', fullName: 'Tester' } }),
}));

vi.mock('@/features/drive/api/driveApi', () => ({
  driveApi: {
    checkFileConflicts: (...args: any[]) => mockCheckFileConflicts(...args),
  },
  formatBytes: (b: number) => `${b} B`,
}));

vi.mock('../api/documentApi', () => ({
  documentApi: {
    uploadWithMetadata: (...args: any[]) => mockUploadWithMetadata(...args),
    initSubmission: vi.fn(),
    completeSubmission: vi.fn(),
  },
}));

vi.mock('@/components/upload/RetentionSelector', () => ({
  DEFAULT_RETENTION_DAYS: 30,
  RetentionSelector: () => <div data-testid="retention-selector" />,
}));

describe('DocumentSubmissionModal conflict check via BE', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockUploadWithMetadata.mockResolvedValue({
      fileId: 'file-1',
      fileName: 'report.pdf',
      sizeBytes: 10,
      storageKey: 'k',
      title: 'Báo cáo',
      author: 'Tester',
    });
  });

  it('opens FileConflictModal on duplicate and passes replaceFileId when user chooses replace', async () => {
    mockCheckFileConflicts.mockResolvedValue([
      {
        originalFileName: 'report.pdf',
        existingFileId: 'existing-file-99',
        existingFileName: 'report.pdf',
        sizeBytes: 512,
        updatedAt: '2026-12-08T00:00:00Z',
        documentVersion: 1,
        suggestedKeepBothName: 'report (1).pdf',
      },
    ]);

    const onSuccess = vi.fn();
    const onClose = vi.fn();

    const { container } = render(
      <DocumentSubmissionModal
        isOpen={true}
        onClose={onClose}
        parentFolderId="folder-1"
        drive="personal"
        onSuccess={onSuccess}
      />
    );

    const fileInput = container.querySelector('input[type="file"]') as HTMLInputElement;
    const file = new File(['abc'], 'report.pdf', { type: 'application/pdf' });
    fireEvent.change(fileInput, { target: { files: [file] } });

    fireEvent.click(screen.getByRole('button', { name: /Tạo hồ sơ tài liệu/i }));

    expect(await screen.findByText('Tùy chọn tải lên')).toBeInTheDocument();
    expect(mockCheckFileConflicts).toHaveBeenCalledWith({
      drive: 'personal',
      departmentId: null,
      folderId: 'folder-1',
      fileNames: ['report.pdf'],
    });
    expect(mockUploadWithMetadata).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Tải lên' }));

    await waitFor(() => {
      expect(mockUploadWithMetadata).toHaveBeenCalledWith(
        expect.objectContaining({
          parentFolderId: 'folder-1',
          replaceFileId: 'existing-file-99',
          drive: 'personal',
        }),
        expect.any(Function)
      );
    });
  });

  it('renames file to suggestedKeepBothName when user chooses keep_both', async () => {
    mockCheckFileConflicts.mockResolvedValue([
      {
        originalFileName: 'report.pdf',
        existingFileId: 'existing-file-99',
        existingFileName: 'report.pdf',
        sizeBytes: 512,
        updatedAt: '2026-12-08T00:00:00Z',
        documentVersion: 1,
        suggestedKeepBothName: 'report (1).pdf',
      },
    ]);

    const { container } = render(
      <DocumentSubmissionModal
        isOpen={true}
        onClose={vi.fn()}
        parentFolderId={null}
        drive="personal"
        onSuccess={vi.fn()}
      />
    );

    const fileInput = container.querySelector('input[type="file"]') as HTMLInputElement;
    const file = new File(['abc'], 'report.pdf', { type: 'application/pdf' });
    fireEvent.change(fileInput, { target: { files: [file] } });

    fireEvent.click(screen.getByRole('button', { name: /Tạo hồ sơ tài liệu/i }));
    expect(await screen.findByText('Tùy chọn tải lên')).toBeInTheDocument();

    fireEvent.click(screen.getByText('Giữ cả hai tệp'));
    fireEvent.click(screen.getByRole('button', { name: 'Tải lên' }));

    await waitFor(() => {
      expect(mockUploadWithMetadata).toHaveBeenCalled();
    });
    const calledPayload = mockUploadWithMetadata.mock.calls[0][0];
    expect(calledPayload.file.name).toBe('report (1).pdf');
    expect(calledPayload.replaceFileId).toBeNull();
  });

  it('transitions cleanly from closed (isOpen=false) to open (isOpen=true) without hook-order crash', () => {
    const { rerender } = render(
      <DocumentSubmissionModal
        isOpen={false}
        onClose={vi.fn()}
        parentFolderId={null}
        drive="personal"
        onSuccess={vi.fn()}
      />
    );

    expect(screen.queryByText('Tạo Hồ Sơ Tài Liệu Mới')).not.toBeInTheDocument();

    rerender(
      <DocumentSubmissionModal
        isOpen={true}
        onClose={vi.fn()}
        parentFolderId={null}
        drive="personal"
        onSuccess={vi.fn()}
      />
    );

    expect(screen.getByText('Tạo Hồ Sơ Tài Liệu Mới')).toBeInTheDocument();
  });
});
