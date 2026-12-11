import apiClient from '@/api/axiosClient';
import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { DriveView } from '../views/DriveView';
import { DepartmentFilesView } from '@/features/department-admin/views/DepartmentFilesView';
import { folderApi } from '../api/folderApi';
import { driveApi } from '../api/driveApi';
import { INITIAL_USER } from '@/features/user/data/mockData';
import type { FolderDto } from '../types/folder.types';

vi.mock('@/features/document-submission', () => ({ useDocumentModals: () => ({}),
  DocumentModalsContainer: () => null, DocumentContextMenu: ({ onDelete }: any) => <button onClick={onDelete}>Xóa tài liệu kiểm thử</button> }));
vi.mock('@/services/upload/large/UploadManagerContext', () => ({ useUploadManager: () => ({ enqueueLarge: vi.fn(), reportPendingCount: vi.fn() }) }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => ({ user: { role: 'DepartmentAdmin' } }) }));
vi.mock('@/api/axiosClient', async (original) => { const actual = await original<typeof import('@/api/axiosClient')>(); return { ...actual, default: { ...actual.default, get: vi.fn(), post: vi.fn(), patch: vi.fn(), delete: vi.fn() } }; });
vi.mock('../api/folderApi', async (original) => ({ folderApi: { ...(await original<typeof import('../api/folderApi')>()).folderApi, getDriveChildren: vi.fn() } }));
vi.mock('../api/driveApi', async (original) => ({ ...await original<typeof import('../api/driveApi')>(), driveApi: {
  getTrashFiles: vi.fn(), getFolderShares: vi.fn(), getFileShares: vi.fn(),
} }));

const folder: FolderDto = { id: 'folder', name: 'Work', driveKind: 'Personal', driveOwnerId: 'owner',
  createdAt: '2026-11-29T00:00:00Z', parentFolderId: null };

describe('Ordinary folder sharing menus', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.mocked(apiClient.delete).mockResolvedValue({});
    vi.mocked(folderApi.getDriveChildren).mockResolvedValue({ folders: [folder], files: [], breadcrumb: [] });
    vi.mocked(driveApi.getTrashFiles).mockResolvedValue({ items: [], totalCount: 0, totalSizeBytes: 0 } as any);
    vi.mocked(driveApi.getFolderShares).mockResolvedValue([]);
  });

  it('Employee folder menu dispatches a folder sharing action rather than a file action', () => {
    const onShareFolder = vi.fn();
    render(<DriveView items={[]} folders={[folder]} currentUser={INITIAL_USER} currentFolderId={null}
      setCurrentFolderId={vi.fn()} searchQuery="" activeFilter="all" setActiveFilter={vi.fn()}
      onOpenNewFolderModal={vi.fn()} onOpenItem={vi.fn()} onToggleStar={vi.fn()} onDeleteFile={vi.fn()}
      onShareItem={vi.fn()} onDownloadItem={vi.fn()} onShareFolder={onShareFolder} />);
    fireEvent.click(screen.getByTitle('Tùy chọn'));
    fireEvent.click(screen.getByRole('button', { name: 'Chia sẻ thư mục' }));
    expect(onShareFolder).toHaveBeenCalledWith(folder);
  });

  it('Department Admin folder menu opens the actual folder-sharing dialog', async () => {
    render(<DepartmentFilesView department={{ id: 'department', name: 'Department' } as any} availableQuotaGB={10} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Tùy chọn thư mục Work' }));
    fireEvent.click(screen.getByRole('button', { name: 'Chia sẻ thư mục' }));
    expect(await screen.findByRole('heading', { name: 'Chia sẻ thư mục' })).toBeInTheDocument();
    await waitFor(() => expect(driveApi.getFolderShares).toHaveBeenCalledWith('folder'));
    expect(driveApi.getFileShares).not.toHaveBeenCalled();
  });
  it.each(['grid', 'list'])('Employee folder deletion uses the folder API in %s view', async (view) => {
    const fileDelete = vi.fn();
    render(<DriveView items={[]} folders={[folder]} currentUser={INITIAL_USER} currentFolderId={null}
      setCurrentFolderId={vi.fn()} searchQuery="" activeFilter="all" setActiveFilter={vi.fn()}
      onOpenNewFolderModal={vi.fn()} onOpenItem={vi.fn()} onToggleStar={vi.fn()} onDeleteFile={fileDelete}
      onShareItem={vi.fn()} onDownloadItem={vi.fn()} onTrashFolder={id => { void folderApi.trashFolder(id); }} />);
    if (view === 'list') fireEvent.click(screen.getByTitle('Xem dạng danh sách'));
    fireEvent.click(screen.getByTitle('Tùy chọn'));
    fireEvent.click(screen.getByRole('button', { name: 'Xoá vào thùng rác' }));
    await waitFor(() => expect(apiClient.delete).toHaveBeenCalledWith('/folders/folder'));
    expect(fileDelete).not.toHaveBeenCalled();
  });

  it('Department Admin trashes a database folder through the folder API and refreshes the listing', async () => {

    render(<DepartmentFilesView department={{ id: 'department', name: 'Department' } as any} availableQuotaGB={10} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Tùy chọn thư mục Work' }));
    vi.mocked(folderApi.getDriveChildren).mockResolvedValue({ folders: [], files: [], breadcrumb: [] });
    fireEvent.click(screen.getByRole('button', { name: 'Xóa thư mục' }));
    await waitFor(() => expect(apiClient.delete).toHaveBeenCalledWith('/folders/folder'));
    expect(apiClient.delete).not.toHaveBeenCalledWith('/files/folder', expect.anything());
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Tùy chọn thư mục Work' })).not.toBeInTheDocument());
  });

  it('ZIP-backed folder packages retain the file deletion endpoint', async () => {
    vi.mocked(folderApi.getDriveChildren).mockResolvedValue({ folders: [], breadcrumb: [], files: [
      { id: 'package', name: 'Uploaded folder', archiveKind: 'folder', sizeBytes: 100, createdAt: folder.createdAt },
    ] } as any);
    render(<DepartmentFilesView department={{ id: 'department', name: 'Department' } as any} availableQuotaGB={10} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Xóa tài liệu kiểm thử' }));
    await waitFor(() => expect(apiClient.delete).toHaveBeenCalledWith('/files/package', expect.objectContaining({ headers: expect.any(Object) })));
    expect(apiClient.delete).not.toHaveBeenCalledWith('/folders/package');
  });

});
