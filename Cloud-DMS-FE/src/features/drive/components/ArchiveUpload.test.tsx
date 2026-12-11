import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { ArchiveBrowser } from './ArchiveBrowser';
import { driveApi } from '../api/driveApi';
import type { DriveItem } from '../types';

vi.mock('@/features/document-submission', () => ({ useDocumentModals: () => ({ containerProps: {} }),
  DocumentModalsContainer: () => null, DocumentContextMenu: () => null }));
vi.mock('../api/driveApi', async original => ({ ...await original<typeof import('../api/driveApi')>(), driveApi: {
  getArchiveTree: vi.fn(), downloadArchiveMember: vi.fn(), getArchiveUploadContext: vi.fn(),
  addArchiveFiles: vi.fn(), getArchiveUpdate: vi.fn(), cancelArchiveUpdate: vi.fn(),
} }));
const file = { id: 'package', name: 'Project', archiveKind: 'folder', owner: { name: 'Owner' } } as DriveItem;
const tree = [
  { id: 'root', path: 'Project', parentPath: '', name: 'Project', isDirectory: true, sizeBytes: 0 },
  { id: 'nested', path: 'Project/Nested', parentPath: 'Project', name: 'Nested', isDirectory: true, sizeBytes: 0 },
  { id: 'old', path: 'Project/old.txt', parentPath: 'Project', name: 'old.txt', isDirectory: false, sizeBytes: 3 },
];
beforeEach(() => {
  vi.clearAllMocks(); sessionStorage.clear();
  vi.mocked(driveApi.getArchiveTree).mockResolvedValue(tree);
  vi.mocked(driveApi.getArchiveUploadContext).mockResolvedValue({ canUpload: true, documentVersion: 3, maxBytes: 100000 });
  vi.mocked(driveApi.addArchiveFiles).mockResolvedValue({ id: 'job', status: 'Queued' });
  vi.mocked(driveApi.getArchiveUpdate).mockResolvedValue({ id: 'job', status: 'Completed', documentVersion: 4 });
});

it('uploads into the current nested directory, retains package identity and refreshes after publication', async () => {
  const updated = vi.fn();
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} onPackageUpdated={updated} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Mở thư mục Nested' }));
  const input = await screen.findByLabelText('Chọn tệp thêm vào thư mục');
  const added = new File(['new'], 'added.txt');
  fireEvent.change(input, { target: { files: [added] } });
  await waitFor(() => expect(updated).toHaveBeenCalledTimes(1));
  expect(driveApi.addArchiveFiles).toHaveBeenCalledWith('package', [added], [], 'Project/Nested', 3, 'keepBoth', expect.any(String), expect.any(Function));
  expect(await screen.findByRole('status')).toHaveTextContent('Đã thêm tệp');
  expect(driveApi.getArchiveTree).toHaveBeenCalledTimes(2);
  expect(screen.getByText('Nested')).toBeInTheDocument();
  expect(sessionStorage.getItem('archive-update:package')).toBeNull();
});

it('keeps recipients read-only and exposes no member mutation menus', async () => {
  vi.mocked(driveApi.getArchiveUploadContext).mockResolvedValue({ canUpload: false, documentVersion: 3, maxBytes: 100000 });
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  await screen.findByText('old.txt');
  expect(screen.queryByRole('button', { name: 'Tải tệp lên' })).not.toBeInTheDocument();
  expect(screen.queryByLabelText('Chọn tệp thêm vào thư mục')).not.toBeInTheDocument();
  const section = screen.getByRole('region', { name: 'Nội dung thư mục Project' });
  fireEvent.drop(section.querySelector('.min-h-\\[calc\\(100vh-14rem\\)\\]') ?? section, { dataTransfer: { files: [new File(['x'], 'x.txt')] } });
  expect(driveApi.addArchiveFiles).not.toHaveBeenCalled();
});

it('retries an ambiguous upload with the same key and payload without allowing double submission', async () => {
  vi.mocked(driveApi.addArchiveFiles).mockRejectedValueOnce(new Error('Connection interrupted'));
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  const input = await screen.findByLabelText('Chọn tệp thêm vào thư mục');
  fireEvent.change(input, { target: { files: [new File(['x'], 'x.txt')] } });
  fireEvent.change(input, { target: { files: [new File(['y'], 'y.txt')] } });
  fireEvent.click(await screen.findByRole('button', { name: 'Thử lại tải lên' }));
  await waitFor(() => expect(driveApi.addArchiveFiles).toHaveBeenCalledTimes(2));
  const [first, second] = vi.mocked(driveApi.addArchiveFiles).mock.calls;
  expect(second.slice(0, 7)).toEqual(first.slice(0, 7));
  await screen.findByText('Đã thêm tệp vào thư mục.');
});

it('preserves selected folder paths and the explicit replacement choice', async () => {
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  const input = await screen.findByLabelText('Chọn thư mục để thêm');
  fireEvent.change(screen.getByLabelText('Xử lý tệp trùng tên'), { target: { value: 'replace' } });
  const added = new File(['x'], 'x.txt'); Object.defineProperty(added, 'webkitRelativePath', { value: 'Selected/Nested/x.txt' });
  fireEvent.change(input, { target: { files: [added] } });
  await waitFor(() => expect(driveApi.addArchiveFiles).toHaveBeenCalled());
  expect(vi.mocked(driveApi.addArchiveFiles).mock.calls[0].slice(0, 6)).toEqual(['package', [added], [], 'Project', 3, 'replace']);
  await screen.findByText('Đã thêm tệp vào thư mục.');
});

it('reports a failed scan without refreshing the manifest or showing success', async () => {
  vi.mocked(driveApi.getArchiveUpdate).mockResolvedValue({ id: 'job', status: 'Failed', failureCode: 'SCAN_FAILED' });
  const updated = vi.fn();
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} onPackageUpdated={updated} />);
  fireEvent.change(await screen.findByLabelText('Chọn tệp thêm vào thư mục'), { target: { files: [new File(['x'], 'x.txt')] } });
  expect(await screen.findByRole('alert')).toHaveTextContent('Nội dung cũ được giữ nguyên');
  expect(updated).not.toHaveBeenCalled(); expect(driveApi.getArchiveTree).toHaveBeenCalledTimes(1);
  expect(screen.getByText('old.txt')).toBeInTheDocument();
});

it('resumes tracking a durable operation after reopening the explorer', async () => {
  sessionStorage.setItem('archive-update:package', 'persisted-job');
  vi.mocked(driveApi.getArchiveUpdate).mockResolvedValue({ id: 'persisted-job', status: 'Completed', documentVersion: 4 });
  const updated = vi.fn();
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} onPackageUpdated={updated} />);
  await waitFor(() => expect(updated).toHaveBeenCalledTimes(1));
  expect(driveApi.getArchiveUpdate).toHaveBeenCalledWith('persisted-job'); expect(driveApi.addArchiveFiles).not.toHaveBeenCalled();
});

it('cancels the known operation and does not claim publication', async () => {
  sessionStorage.setItem('archive-update:package', 'persisted-job');
  vi.mocked(driveApi.getArchiveUpdate).mockResolvedValue({ id: 'persisted-job', status: 'Running' });
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Hủy cập nhật' }));
  await waitFor(() => expect(driveApi.cancelArchiveUpdate).toHaveBeenCalledWith('persisted-job'));
  expect(screen.queryByText('Đã thêm tệp vào thư mục.')).not.toBeInTheDocument();
});
