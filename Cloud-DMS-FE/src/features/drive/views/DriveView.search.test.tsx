import React from 'react';
import { describe, it, expect, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';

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
import type { DriveCurrentUser, DriveItem } from '../types';
import type { FolderDto } from '../types/folder.types';

const user: DriveCurrentUser = {
  id: 'u1',
  fullName: 'Người Dùng',
  email: 'u1@test.com',
};

const mockFiles: DriveItem[] = [
  {
    id: 'file-1',
    name: 'bao-cao-tai-chinh.xlsx',
    type: 'file',
    size: 1024,
    sizeFormatted: '1 KB',
    updatedAt: '2026-11-30',
    createdAt: '2026-11-30',
    parentId: null,
    trashed: false,
    owner: { name: 'Người Dùng', email: 'u1@test.com' },
    sharedWith: [],
    starred: false,
    fileType: 'sheet',
    extension: 'xlsx',
    tags: ['taichinh', '2026'],
    metadata: {
      id: 'm1',
      fileEntryId: 'file-1',
      title: 'Báo cáo tài chính quý 4',
      author: 'Kế toán',
      releaseYear: 2026,
      issueYear: 2026,
      keywords: 'tài chính, quý 4',
      abstract: 'Tóm tắt tình hình tài chính quý 4 năm 2026',
    },
  },
  {
    id: 'file-2',
    name: 'hop-dong-lao-dong.pdf',
    type: 'file',
    size: 2048,
    sizeFormatted: '2 KB',
    updatedAt: '2026-11-29',
    createdAt: '2026-11-29',
    parentId: null,
    trashed: false,
    owner: { name: 'Người Dùng', email: 'u1@test.com' },
    sharedWith: [],
    starred: false,
    fileType: 'pdf',
    extension: 'pdf',
    tags: ['hopdong', 'hr'],
  },
];

const mockFolders: FolderDto[] = [
  {
    id: 'folder-1',
    name: 'Tài liệu Kế toán',
    parentFolderId: null,
    driveKind: 'Personal',
    driveOwnerId: 'u1',
    createdAt: '2026-11-20T00:00:00Z',
  },
  {
    id: 'folder-2',
    name: 'Hợp đồng nhân sự',
    parentFolderId: null,
    driveKind: 'Personal',
    driveOwnerId: 'u1',
    createdAt: '2026-11-21T00:00:00Z',
  },
];

describe('DriveView — Ô tìm kiếm tệp tin (Search Box)', () => {
  it('hiển thị ô tìm kiếm với placeholder chuẩn và icon Search', () => {
    render(
      <DriveView
        items={mockFiles}
        folders={mockFolders}
        currentUser={user}
        currentFolderId={null}
        setCurrentFolderId={vi.fn()}
        searchQuery=""
        onSearchChange={vi.fn()}
        activeFilter="all"
        setActiveFilter={vi.fn()}
        onOpenNewFolderModal={vi.fn()}
        onOpenItem={vi.fn()}
        onToggleStar={vi.fn()}
        onDeleteFile={vi.fn()}
        onShareItem={vi.fn()}
        onDownloadItem={vi.fn()}
      />
    );

    const searchInput = screen.getByPlaceholderText('Tìm theo tên, từ khóa, tóm tắt...');
    expect(searchInput).toBeInTheDocument();
    expect(searchInput).toHaveValue('');
  });

  it('gọi onSearchChange khi người dùng gõ từ khóa tìm kiếm', () => {
    const onSearchChange = vi.fn();
    render(
      <DriveView
        items={mockFiles}
        folders={mockFolders}
        currentUser={user}
        currentFolderId={null}
        setCurrentFolderId={vi.fn()}
        searchQuery=""
        onSearchChange={onSearchChange}
        activeFilter="all"
        setActiveFilter={vi.fn()}
        onOpenNewFolderModal={vi.fn()}
        onOpenItem={vi.fn()}
        onToggleStar={vi.fn()}
        onDeleteFile={vi.fn()}
        onShareItem={vi.fn()}
        onDownloadItem={vi.fn()}
      />
    );

    const searchInput = screen.getByPlaceholderText('Tìm theo tên, từ khóa, tóm tắt...');
    fireEvent.change(searchInput, { target: { value: 'tài chính' } });
    expect(onSearchChange).toHaveBeenCalledWith('tài chính');
  });

  it('hiển thị nút X để xóa tìm kiếm khi có searchQuery và bấm nút X sẽ xóa truy vấn', () => {
    const onSearchChange = vi.fn();
    render(
      <DriveView
        items={mockFiles}
        folders={mockFolders}
        currentUser={user}
        currentFolderId={null}
        setCurrentFolderId={vi.fn()}
        searchQuery="tài chính"
        onSearchChange={onSearchChange}
        activeFilter="all"
        setActiveFilter={vi.fn()}
        onOpenNewFolderModal={vi.fn()}
        onOpenItem={vi.fn()}
        onToggleStar={vi.fn()}
        onDeleteFile={vi.fn()}
        onShareItem={vi.fn()}
        onDownloadItem={vi.fn()}
      />
    );

    const clearButton = screen.getByTitle('Xóa tìm kiếm');
    expect(clearButton).toBeInTheDocument();

    fireEvent.click(clearButton);
    expect(onSearchChange).toHaveBeenCalledWith('');
  });

  it('lọc danh sách tệp và thư mục theo từ khóa tìm kiếm ở client khi không phải serverSearched', () => {
    render(
      <DriveView
        items={mockFiles}
        folders={mockFolders}
        currentUser={user}
        currentFolderId={null}
        setCurrentFolderId={vi.fn()}
        searchQuery="lao-dong"
        activeFilter="all"
        setActiveFilter={vi.fn()}
        onOpenNewFolderModal={vi.fn()}
        onOpenItem={vi.fn()}
        onToggleStar={vi.fn()}
        onDeleteFile={vi.fn()}
        onShareItem={vi.fn()}
        onDownloadItem={vi.fn()}
      />
    );

    // Tệp hợp đồng lao động khớp
    expect(screen.getByText('hop-dong-lao-dong.pdf')).toBeInTheDocument();
    // Tệp báo cáo tài chính không khớp
    expect(screen.queryByText('Báo cáo tài chính quý 4')).not.toBeInTheDocument();
    // Thư mục không chứa 'lao-dong' sẽ bị ẩn
    expect(screen.queryByText('Tài liệu Kế toán')).not.toBeInTheDocument();
  });

  it('hiển thị giao diện thông báo không tìm thấy kết quả kèm nút Xóa bộ lọc khi tìm kiếm không có kết quả', () => {
    const onSearchChange = vi.fn();
    render(
      <DriveView
        items={mockFiles}
        folders={mockFolders}
        currentUser={user}
        currentFolderId={null}
        setCurrentFolderId={vi.fn()}
        searchQuery="tukhoakhongtontai123"
        onSearchChange={onSearchChange}
        activeFilter="all"
        setActiveFilter={vi.fn()}
        onOpenNewFolderModal={vi.fn()}
        onOpenItem={vi.fn()}
        onToggleStar={vi.fn()}
        onDeleteFile={vi.fn()}
        onShareItem={vi.fn()}
        onDownloadItem={vi.fn()}
      />
    );

    expect(screen.getByText('Không tìm thấy tài liệu phù hợp với "tukhoakhongtontai123"')).toBeInTheDocument();
    const resetBtn = screen.getByText('Xóa bộ lọc tìm kiếm');
    expect(resetBtn).toBeInTheDocument();

    fireEvent.click(resetBtn);
    expect(onSearchChange).toHaveBeenCalledWith('');
  });
});
