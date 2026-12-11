import React from 'react';
import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { FileConflictModal, ConflictingFileItem } from './FileConflictModal';

describe('FileConflictModal (Google Drive style)', () => {
  const dummyFile = new File(['sample content'], 'tai-lieu.pdf', { type: 'application/pdf' });
  const mockConflictingItem: ConflictingFileItem = {
    file: dummyFile,
    existingItem: {
      id: 'existing-file-123',
      name: 'tai-lieu.pdf',
      sizeBytes: 1024 * 500,
      documentVersion: 2,
    },
    suggestedKeepBothName: 'tai-lieu (1).pdf',
  };

  it('renders nothing when isOpen is false or conflictingItem is null', () => {
    const { container, rerender } = render(
      <FileConflictModal
        isOpen={false}
        conflictingItem={mockConflictingItem}
        totalConflictsRemaining={1}
        onResolve={vi.fn()}
        onCancel={vi.fn()}
      />
    );
    expect(container.firstChild).toBeNull();

    rerender(
      <FileConflictModal
        isOpen={true}
        conflictingItem={null}
        totalConflictsRemaining={0}
        onResolve={vi.fn()}
        onCancel={vi.fn()}
      />
    );
    expect(container.firstChild).toBeNull();
  });

  it('renders Google Drive style title, description and choices', () => {
    render(
      <FileConflictModal
        isOpen={true}
        conflictingItem={mockConflictingItem}
        totalConflictsRemaining={1}
        onResolve={vi.fn()}
        onCancel={vi.fn()}
      />
    );

    expect(screen.getByText('Tùy chọn tải lên')).toBeInTheDocument();
    expect(screen.getByText('tai-lieu.pdf')).toBeInTheDocument();
    expect(screen.getByText(/đã tồn tại ở vị trí này/i)).toBeInTheDocument();
    expect(screen.getByText('Thay thế tệp hiện có')).toBeInTheDocument();
    expect(screen.getByText('Giữ cả hai tệp')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Hủy/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Tải lên/i })).toBeInTheDocument();
  });

  it('calls onResolve with "replace" choice when clicking "Tải lên"', () => {
    const onResolve = vi.fn();
    render(
      <FileConflictModal
        isOpen={true}
        conflictingItem={mockConflictingItem}
        totalConflictsRemaining={1}
        onResolve={onResolve}
        onCancel={vi.fn()}
      />
    );

    const uploadBtn = screen.getByRole('button', { name: /Tải lên/i });
    fireEvent.click(uploadBtn);

    expect(onResolve).toHaveBeenCalledWith('replace', false);
  });

  it('allows switching to "keep_both" choice and submitting', () => {
    const onResolve = vi.fn();
    render(
      <FileConflictModal
        isOpen={true}
        conflictingItem={mockConflictingItem}
        totalConflictsRemaining={1}
        onResolve={onResolve}
        onCancel={vi.fn()}
      />
    );

    const keepBothOption = screen.getByText('Giữ cả hai tệp');
    fireEvent.click(keepBothOption);

    const uploadBtn = screen.getByRole('button', { name: /Tải lên/i });
    fireEvent.click(uploadBtn);

    expect(onResolve).toHaveBeenCalledWith('keep_both', false);
  });

  it('calls onCancel when clicking "Hủy"', () => {
    const onCancel = vi.fn();
    render(
      <FileConflictModal
        isOpen={true}
        conflictingItem={mockConflictingItem}
        totalConflictsRemaining={1}
        onResolve={vi.fn()}
        onCancel={onCancel}
      />
    );

    const cancelBtn = screen.getByRole('button', { name: /Hủy/i });
    fireEvent.click(cancelBtn);

    expect(onCancel).toHaveBeenCalledTimes(1);
  });
});
