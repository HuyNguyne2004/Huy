import React from 'react';
import { describe, it, expect, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';

// Mock cụm Document Submission để render DriveView gọn nhẹ trong jsdom.
vi.mock('@/features/document-submission', () => ({
  useDocumentModals: () => ({
    openSubmission: vi.fn(),
    openDetails: vi.fn(),
    containerProps: {},
  }),
  DocumentModalsContainer: () => null,
  DocumentContextMenu: () => null,
}));

import { DriveView } from './DriveView';
import type { FolderDto } from '../types/folder.types';
import type { DriveCurrentUser } from '../types';

const user: DriveCurrentUser = {
  id: 'u1', fullName: 'Người Dùng', email: 'u1@test.com',
};

function renderDrive(
  folders: FolderDto[],
  driveKind: 'Personal' | 'DepartmentShared',
  options?: { onTrashFolder?: (folderId: string) => void; isReadOnly?: boolean }
) {
  return render(
    <DriveView
      items={[]}
      currentUser={user}
      currentFolderId={null}
      setCurrentFolderId={vi.fn()}
      searchQuery=""
      activeFilter="all"
      setActiveFilter={vi.fn()}
      onOpenNewFolderModal={vi.fn()}
      onOpenItem={vi.fn()}
      onToggleStar={vi.fn()}
      onDeleteFile={vi.fn()}
      onShareItem={vi.fn()}
      onDownloadItem={vi.fn()}
      folders={folders}
      driveKind={driveKind}
      onConfirmHandover={vi.fn()}
      onTrashFolder={options?.onTrashFolder}
      isReadOnly={options?.isReadOnly}
    />
  );
}

const baseFolder = (over: Partial<FolderDto>): FolderDto => ({
  id: 'f1', name: 'Thư mục', parentFolderId: null,
  driveKind: 'DepartmentShared', driveOwnerId: 'dept', createdAt: '2026-11-29T00:00:00Z',
  ...over,
});

describe('DriveView — nhãn nhận biết thư mục bàn giao (EARS-26/28)', () => {
  it('DepartmentShared + người tiếp nhận: hiện "Bàn giao cho bạn · Chỉ xem", không có nút xác nhận', () => {
    renderDrive([baseFolder({ isPendingHandover: true, isHandoverRecipient: true })], 'DepartmentShared');

    expect(screen.getByText('Bàn giao cho bạn · Chỉ xem')).toBeInTheDocument();
    expect(screen.queryByText('Chờ xác nhận')).not.toBeInTheDocument();
    expect(screen.queryByText('Xác nhận tiếp nhận')).not.toBeInTheDocument();
  });

  it('DepartmentShared + quản lý xem: hiện "Bàn giao cho: {tên}"', () => {
    renderDrive([baseFolder({ isPendingHandover: true, handoverRecipientName: 'Dev B' })], 'DepartmentShared');

    expect(screen.getByText('Bàn giao cho: Dev B')).toBeInTheDocument();
    expect(screen.queryByText('Xác nhận tiếp nhận')).not.toBeInTheDocument();
  });

  it('DepartmentShared + không có người tiếp nhận (Custody): hiện "Trưởng phòng lưu giữ"', () => {
    renderDrive([baseFolder({ isPendingHandover: true })], 'DepartmentShared');

    expect(screen.getByText('Trưởng phòng lưu giữ')).toBeInTheDocument();
    expect(screen.queryByText('Xác nhận tiếp nhận')).not.toBeInTheDocument();
  });

  it('Personal + pending: vẫn hiện "Chờ xác nhận" và nút xác nhận (không hồi quy)', () => {
    renderDrive(
      [baseFolder({ id: 'p1', driveKind: 'Personal', driveOwnerId: 'u1', isPendingHandover: true })],
      'Personal'
    );

    expect(screen.getByText('Chờ xác nhận')).toBeInTheDocument();
    expect(screen.getByText('Xác nhận tiếp nhận')).toBeInTheDocument();
  });

  it('DepartmentShared + pending (DepartmentAdmin): vẫn hiện menu Tùy chọn và gọi onTrashFolder khi xác nhận xóa', () => {
    const onTrashFolder = vi.fn();
    const confirmSpy = vi.spyOn(window, 'confirm').mockReturnValue(true);
    try {
      renderDrive(
        [baseFolder({ id: 's1', driveKind: 'DepartmentShared', isPendingHandover: true })],
        'DepartmentShared',
        { onTrashFolder, isReadOnly: false }
      );

      fireEvent.click(screen.getByTitle('Tùy chọn'));
      expect(screen.getByText('Đổi tên')).toBeInTheDocument();
      expect(screen.getByText('Di chuyển')).toBeInTheDocument();
      const trashButton = screen.getByText('Xoá vào thùng rác');
      fireEvent.click(trashButton);

      expect(confirmSpy).toHaveBeenCalledTimes(1);
      expect(onTrashFolder).toHaveBeenCalledWith('s1');
    } finally {
      confirmSpy.mockRestore();
    }
  });

  it('DepartmentShared + pending + isReadOnly: ẩn menu Tùy chọn', () => {
    renderDrive(
      [baseFolder({ id: 's2', driveKind: 'DepartmentShared', isPendingHandover: true })],
      'DepartmentShared',
      { isReadOnly: true }
    );

    expect(screen.queryByTitle('Tùy chọn')).not.toBeInTheDocument();
  });
});
