import React from 'react';
import { beforeEach, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { SharedStoreView } from './SharedStoreView';
import { folderApi } from '@/features/drive/api/folderApi';
import { driveApi } from '@/features/drive/api/driveApi';

const auth = vi.hoisted(() => ({ user: { id: 'manager', role: 'DepartmentAdmin', departmentId: 'department' } }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => auth }));
vi.mock('../context/DepartmentContext', () => ({ useDepartment: () => ({ departmentId: 'department' }) }));
vi.mock('@/services/upload/large/UploadManagerContext', () => ({ useUploadManager: () => ({
  enqueueLarge: vi.fn(), reportPendingCount: vi.fn(), registerRegularUpload: vi.fn(),
}) }));
vi.mock('@/features/document-submission', () => ({ useDocumentModals: () => ({}), DocumentModalsContainer: () => null,
  DocumentContextMenu: ({ file, onShare }: any) => onShare ? <button onClick={onShare}>Chia sẻ tệp {file.name}</button> : null,
}));
vi.mock('@/features/drive/api/folderApi', () => ({ folderApi: { getRoot: vi.fn(), getChildren: vi.fn(), confirmHandover: vi.fn() } }));
vi.mock('@/features/drive/api/driveApi', () => ({ formatBytes: (size: number) => `${size} B`, driveApi: {
  getFolderShares: vi.fn(), getFileShares: vi.fn(), getFolderShareCandidates: vi.fn(), getShareCandidates: vi.fn(),
  shareFolder: vi.fn(), shareFile: vi.fn(), revokeFolderShare: vi.fn(), revokeShare: vi.fn(),
} }));

const handover = { id: 'handover', name: '[Bàn giao] Employee', parentFolderId: null,
  driveKind: 'DepartmentShared' as const, driveOwnerId: 'department', createdAt: '2026-12-10T00:00:00Z',
  isPendingHandover: true };
const root = () => ({ folders: [{ ...handover }], files: [], breadcrumb: [], isReadOnly: false });

beforeEach(() => {
  vi.resetAllMocks();
  auth.user.role = 'DepartmentAdmin'; auth.user.departmentId = 'department';
  vi.mocked(folderApi.getRoot).mockResolvedValue(root());
  vi.mocked(folderApi.getChildren).mockResolvedValue({ folders: [], files: [], breadcrumb: [], isReadOnly: false });
  vi.mocked(driveApi.getFolderShares).mockResolvedValue([]);
  vi.mocked(driveApi.getFileShares).mockResolvedValue([]);
  vi.mocked(driveApi.getFolderShareCandidates).mockResolvedValue([]);
  vi.mocked(driveApi.getShareCandidates).mockResolvedValue([]);
  vi.mocked(driveApi.shareFolder).mockResolvedValue({});
  vi.mocked(driveApi.shareFile).mockResolvedValue({});
});

async function shareToEmployee() {
  const input = screen.getByRole('combobox', { name: 'Email người nhận' });
  await waitFor(() => expect(input).toBeEnabled());
  fireEvent.change(input, { target: { value: 'employee@example.test' } });
  await act(async () => { fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Chia sẻ' })); });
}

it.each([true, false])('shares a department folder (handover=%s) through the real dialog and folder API', async pending => {
  const response = root(); response.folders[0].isPendingHandover = pending;
  vi.mocked(folderApi.getRoot).mockResolvedValue(response);
  render(<SharedStoreView />);
  fireEvent.click(await screen.findByTitle('Tùy chọn'));
  fireEvent.click(screen.getByRole('button', { name: 'Chia sẻ thư mục' }));
  expect(await screen.findByRole('heading', { name: 'Chia sẻ thư mục' })).toBeInTheDocument();
  await shareToEmployee();
  await waitFor(() => expect(driveApi.shareFolder).toHaveBeenCalledWith('handover', 'employee@example.test', 'Viewer'));
  expect(driveApi.getFolderShares).toHaveBeenCalledWith('handover');
  expect(driveApi.shareFile).not.toHaveBeenCalled();
  await waitFor(() => expect(folderApi.getRoot).toHaveBeenCalledTimes(2));
  expect(response.folders[0].isPendingHandover).toBe(pending);
  expect(folderApi.confirmHandover).not.toHaveBeenCalled();
});

it('shares a subfolder inside a handover container without unlocking it', async () => {
  vi.mocked(folderApi.getChildren).mockResolvedValue({ folders: [{ ...handover, id: 'subfolder', name: 'Project',
    parentFolderId: 'handover', isPendingHandover: false }], files: [], breadcrumb: [], isReadOnly: false });
  render(<SharedStoreView />);
  fireEvent.click(await screen.findByText(handover.name));
  await waitFor(() => expect(folderApi.getChildren).toHaveBeenCalledWith('handover', 'DepartmentShared', 'department'));
  await screen.findByText('Project');
  fireEvent.click(screen.getByTitle('Tùy chọn'));
  fireEvent.click(screen.getByRole('button', { name: 'Chia sẻ thư mục' }));
  await shareToEmployee();
  await waitFor(() => expect(driveApi.shareFolder).toHaveBeenCalledWith('subfolder', 'employee@example.test', 'Viewer'));
  expect(folderApi.confirmHandover).not.toHaveBeenCalled();
});

it.each(['grid', 'list'])('connects file sharing inside the handover folder to the file API in %s view', async view => {
  vi.mocked(folderApi.getChildren).mockResolvedValue({ folders: [], files: [{ id: 'file', name: 'report.txt', sizeBytes: 20, folderId: 'handover',
    createdAt: handover.createdAt }], breadcrumb: [], isReadOnly: false });
  render(<SharedStoreView />);
  fireEvent.click(await screen.findByText(handover.name));
  await screen.findByText('report.txt');
  if (view === 'list') fireEvent.click(screen.getByTitle('Xem dạng danh sách'));
  fireEvent.click(await screen.findByRole('button', { name: 'Chia sẻ tệp report.txt' }));
  expect(await screen.findByRole('heading', { name: 'Chia sẻ tài liệu' })).toBeInTheDocument();
  await shareToEmployee();
  await waitFor(() => expect(driveApi.shareFile).toHaveBeenCalledWith('file', 'employee@example.test', 'Viewer'));
  expect(driveApi.shareFolder).not.toHaveBeenCalled();
  expect(folderApi.confirmHandover).not.toHaveBeenCalled();
});

it.each(['grid', 'list'])('hides file sharing for a read-only viewer in %s view', async view => {
  vi.mocked(folderApi.getRoot).mockResolvedValue({ folders: [], files: [{ id: 'file', name: 'report.txt', sizeBytes: 20,
    createdAt: handover.createdAt }], breadcrumb: [], isReadOnly: true });
  render(<SharedStoreView />);
  await screen.findByText('report.txt');
  if (view === 'list') fireEvent.click(screen.getByTitle('Xem dạng danh sách'));
  expect(screen.queryByRole('button', { name: 'Chia sẻ tệp report.txt' })).not.toBeInTheDocument();
  expect(screen.queryByTitle('Chia sẻ')).not.toBeInTheDocument();
  expect(driveApi.getFileShares).not.toHaveBeenCalled();
});

it.each([
  ['Employee', 'department', false], ['TenantAdmin', 'department', false],
  ['DepartmentAdmin', 'other', false], ['DepartmentAdmin', 'department', true],
] as const)('does not offer handover resharing for %s / %s / readOnly=%s', async (role, departmentId, readOnly) => {
  auth.user.role = role; auth.user.departmentId = departmentId;
  vi.mocked(folderApi.getRoot).mockResolvedValue({ ...root(), isReadOnly: readOnly });
  render(<SharedStoreView />);
  await screen.findByText(handover.name);
  expect(screen.queryByTitle('Tùy chọn')).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Chia sẻ thư mục' })).not.toBeInTheDocument();
  expect(driveApi.getFolderShares).not.toHaveBeenCalled();
  expect(driveApi.shareFolder).not.toHaveBeenCalled();
});
