import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { EmployeeSharedStoreView } from './EmployeeSharedStoreView';
import { folderApi } from '@/features/drive/api/folderApi';
import { driveApi } from '@/features/drive/api/driveApi';

vi.mock('@/context/AuthContext', () => ({ useAuth: () => ({ user: { id: 'employee', departmentId: 'department' } }) }));
vi.mock('@/features/document-submission', () => ({ useDocumentModals: () => ({ containerProps: {} }),
  DocumentModalsContainer: () => null, DocumentContextMenu: () => null }));
vi.mock('@/features/drive/api/folderApi', () => ({ folderApi: { getDriveChildren: vi.fn() } }));
vi.mock('@/features/drive/api/driveApi', async original => ({ ...await original<typeof import('@/features/drive/api/driveApi')>(),
  driveApi: { getArchiveTree: vi.fn(), downloadArchiveMember: vi.fn(), downloadFile: vi.fn(), getArchiveUploadContext: vi.fn() } }));

it('opens an uploaded folder in Employee Kho chung, downloads a member and returns without resetting the listing', async () => {
  vi.mocked(driveApi.getArchiveUploadContext).mockResolvedValue({ documentVersion: 1, canUpload: false, maxBytes: 1000 });
  vi.mocked(folderApi.getDriveChildren).mockResolvedValue({ folders: [], breadcrumb: [], files: [
    { id: 'package', name: 'Project', archiveKind: 'folder', sizeBytes: 42, createdAt: '2026-12-11T00:00:00Z',
      contentType: 'application/zip', ownerName: 'Owner' } as any] });
  vi.mocked(driveApi.getArchiveTree).mockResolvedValue([{ id: 'member', path: 'note.txt', parentPath: '',
    name: 'note.txt', isDirectory: false, sizeBytes: 42 }]);
  vi.mocked(driveApi.downloadArchiveMember).mockResolvedValue(undefined);
  render(<EmployeeSharedStoreView currentUser={{ id: 'employee', fullName: 'Employee', email: 'employee@example.test' } as any}
    onShowToast={vi.fn()} />);
  fireEvent.click(await screen.findByText('Project'));
  fireEvent.click(await screen.findByRole('button', { name: 'Tải note.txt' }));
  await waitFor(() => expect(driveApi.downloadArchiveMember).toHaveBeenCalledWith('package', 'member', 'note.txt'));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  fireEvent.click(screen.getByText('Quay lại thư mục chứa'));
  expect(screen.getByText('Project')).toBeInTheDocument(); expect(folderApi.getDriveChildren).toHaveBeenCalledTimes(1);
});
