import React, { useState } from 'react';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { ArchiveBrowser, ArchiveExplorerBoundary, archiveRootPath } from './ArchiveBrowser';
import { driveApi, ArchiveMember } from '../api/driveApi';
import type { DriveItem } from '../types';

const modals = vi.hoisted(() => ({ container: vi.fn(() => null), open: vi.fn() }));
vi.mock('@/features/document-submission', () => ({ useDocumentModals: () => ({ openSubmission: modals.open, containerProps: {} }),
  DocumentModalsContainer: modals.container, DocumentContextMenu: () => { throw new Error('Member IDs must not enter document menus'); } }));
vi.mock('../api/driveApi', async original => ({ ...await original<typeof import('../api/driveApi')>(),
  driveApi: { getArchiveTree: vi.fn(), downloadArchiveMember: vi.fn(), getArchiveUploadContext: vi.fn() } }));

const file = { id: 'package', name: 'Project', archiveKind: 'folder', owner: { name: 'Owner', email: 'owner@example.test' } } as DriveItem;
const dir = (id: string, path: string, parentPath: string): ArchiveMember => ({ id, path, parentPath,
  name: path.split('/').at(-1)!, isDirectory: true, sizeBytes: 0 });
const member = (id: string, path: string, parentPath: string): ArchiveMember => ({ ...dir(id, path, parentPath), isDirectory: false, sizeBytes: 42 });
const tree = [dir('root', 'Project', ''), dir('nested', 'Project/Nested', 'Project'),
  dir('empty', 'Project/Empty', 'Project'), member('root-note', 'Project/note.txt', 'Project'),
  member('nested-note', 'Project/Nested/note.txt', 'Project/Nested')];
beforeEach(() => {
  vi.clearAllMocks(); vi.mocked(driveApi.getArchiveTree).mockResolvedValue(tree);
  vi.mocked(driveApi.downloadArchiveMember).mockResolvedValue(undefined);
  vi.mocked(driveApi.getArchiveUploadContext).mockResolvedValue({ documentVersion: 1, canUpload: false, maxBytes: 1000 });
});

it('uses the real explorer inline, navigates nested paths and downloads by package/member IDs', async () => {
  const close = vi.fn(); const whole = vi.fn();
  render(<ArchiveBrowser file={file} onClose={close} onDownloadPackage={whole} />);
  expect(await screen.findByText('note.txt')).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(screen.getByTitle('Xem dạng lưới')).toBeInTheDocument();
  expect(screen.getByTitle('Xem dạng danh sách')).toBeInTheDocument();
  expect(screen.queryByText('Invalid Date')).not.toBeInTheDocument();
  expect(screen.queryByText('Chưa có từ khóa')).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Mở thư mục Project' })).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Tải note.txt' }));
  await waitFor(() => expect(driveApi.downloadArchiveMember).toHaveBeenCalledWith('package', 'root-note', 'note.txt'));
  fireEvent.keyDown(screen.getByRole('button', { name: 'Mở thư mục Nested' }), { key: 'Enter' });
  fireEvent.click(await screen.findByRole('button', { name: 'Tải note.txt' }));
  await waitFor(() => expect(driveApi.downloadArchiveMember).toHaveBeenLastCalledWith('package', 'nested-note', 'note.txt'));
  expect(driveApi.getArchiveTree).toHaveBeenCalledTimes(1);
  fireEvent.click(screen.getByRole('button', { name: 'Project' }));
  expect(await screen.findByRole('button', { name: 'Mở thư mục Empty' })).toBeInTheDocument();
  fireEvent.click(screen.getByText('Tải thư mục về máy'));
  await waitFor(() => expect(whole).toHaveBeenCalledTimes(1));
});

it('keeps list mode while navigating and shows no unsupported member actions or invented dates', async () => {
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  await screen.findByText('note.txt'); fireEvent.click(screen.getByTitle('Xem dạng danh sách'));
  expect(screen.getByRole('table')).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Mở thư mục Nested' }));
  expect(screen.getByRole('table')).toBeInTheDocument();
  expect(within(screen.getByRole('table')).getByText('—')).toBeInTheDocument();
  for (const name of ['Nộp tài liệu', 'Đổi tên', 'Chia sẻ', 'Tùy chọn', 'Chuyển vào thùng rác', 'Xem chi tiết thông tin về tệp'])
    expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
  expect(modals.container).not.toHaveBeenCalled(); expect(modals.open).not.toHaveBeenCalled();
});

it('shows empty directories without upload prompts and searches only the current directory', async () => {
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  await screen.findByText('note.txt');
  fireEvent.click(screen.getByRole('button', { name: 'Mở thư mục Empty' }));
  expect(screen.getByText('Thư mục này chưa có nội dung.')).toBeInTheDocument();
  expect(screen.queryByText(/Kéo thả tệp từ máy tính/)).not.toBeInTheDocument();
  fireEvent.change(screen.getByPlaceholderText('Tìm theo tên trong thư mục...'), { target: { value: 'note' } });
  expect(screen.queryByText('note.txt')).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Project' }));
  expect(screen.getByPlaceholderText('Tìm theo tên trong thư mục...')).toHaveValue('');
  expect(screen.getByText('note.txt')).toBeInTheDocument();
});

it('hides stale contents on refresh, reports revoked access and allows retry', async () => {
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  await screen.findByText('note.txt');
  vi.mocked(driveApi.getArchiveTree).mockRejectedValueOnce(new Error('Access revoked'));
  fireEvent.click(screen.getByRole('button', { name: 'Làm mới thư mục' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Access revoked');
  expect(screen.queryByText('note.txt')).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Làm mới thư mục' }));
  expect(await screen.findByText('note.txt')).toBeInTheDocument();
});

it('shows member download failures without claiming success', async () => {
  vi.mocked(driveApi.downloadArchiveMember).mockRejectedValue(new Error('Download denied'));
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Tải note.txt' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Download denied');
});

it('downloads nested ZIP members as files and uses the refreshed manifest member IDs', async () => {
  const oldRows = [dir('root', 'Project', ''), member('old-zip', 'Project/bundle.zip', 'Project')];
  vi.mocked(driveApi.getArchiveTree).mockResolvedValueOnce(oldRows)
    .mockResolvedValueOnce([oldRows[0], { ...oldRows[1], id: 'new-zip' }]);
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  fireEvent.click(await screen.findByText('bundle.zip'));
  await waitFor(() => expect(driveApi.downloadArchiveMember).toHaveBeenCalledWith('package', 'old-zip', 'bundle.zip'));
  await waitFor(() => expect(screen.getByRole('button', { name: 'Làm mới thư mục' })).toBeEnabled());
  fireEvent.click(screen.getByRole('button', { name: 'Làm mới thư mục' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Tải bundle.zip' }));
  await waitFor(() => expect(driveApi.downloadArchiveMember).toHaveBeenLastCalledWith('package', 'new-zip', 'bundle.zip'));
  expect(driveApi.getArchiveTree).toHaveBeenCalledTimes(2);
});

it('preserves the current directory, search and list layout when refreshing its manifest', async () => {
  render(<ArchiveBrowser file={file} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Mở thư mục Nested' }));
  fireEvent.click(screen.getByTitle('Xem dạng danh sách'));
  fireEvent.change(screen.getByPlaceholderText('Tìm theo tên trong thư mục...'), { target: { value: 'note' } });
  fireEvent.click(screen.getByRole('button', { name: 'Làm mới thư mục' }));
  expect(await screen.findByRole('table')).toBeInTheDocument();
  expect(screen.getByPlaceholderText('Tìm theo tên trong thư mục...')).toHaveValue('note');
  expect(screen.queryByRole('button', { name: 'Mở thư mục Empty' })).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Project' })).toBeInTheDocument();
});

it('ignores an old manifest response when a different package opens', async () => {
  let finish!: (rows: ArchiveMember[]) => void;
  vi.mocked(driveApi.getArchiveTree).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }))
    .mockResolvedValueOnce([member('second', 'second.txt', '')]);
  const props = { onClose: vi.fn(), onDownloadPackage: vi.fn() };
  const view = render(<ArchiveBrowser file={file} {...props} />);
  view.rerender(<ArchiveBrowser file={{ ...file, id: 'second', name: 'Other' }} {...props} />);
  await screen.findByText('second.txt'); await act(async () => { finish(tree); });
  expect(screen.getByText('second.txt')).toBeInTheDocument(); expect(screen.queryByText('note.txt')).not.toBeInTheDocument();
});

it('returns to the mounted parent explorer with its state intact', async () => {
  function Parent() {
    const [opened, setOpened] = useState<DriveItem | null>(null); const [query, setQuery] = useState('');
    return <ArchiveExplorerBoundary file={opened} onClose={() => setOpened(null)} onDownloadPackage={vi.fn()}>
      <input aria-label="Original search" value={query} onChange={e => setQuery(e.target.value)} />
      <button onClick={() => setOpened(file)}>Open upload</button>
    </ArchiveExplorerBoundary>;
  }
  render(<Parent />);
  fireEvent.change(screen.getByRole('textbox', { name: 'Original search' }), { target: { value: 'saved filter' } });
  fireEvent.click(screen.getByText('Open upload')); await screen.findByText('note.txt');
  expect(screen.queryByRole('textbox', { name: 'Original search' })).not.toBeInTheDocument();
  fireEvent.click(screen.getByText('Quay lại thư mục chứa'));
  expect(screen.getByRole('textbox', { name: 'Original search' })).toHaveValue('saved filter');
  fireEvent.click(screen.getByText('Open upload')); await screen.findByText('note.txt');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate')); });
  expect(screen.getByRole('textbox', { name: 'Original search' })).toHaveValue('saved filter');
});

it('routes containing-folder breadcrumbs to the parent and never treats internal paths as folder IDs', async () => {
  const navigate = vi.fn(); const close = vi.fn();
  render(<ArchiveBrowser file={file} rootLabel="Kho chung" parentBreadcrumb={[{ id: 'real-folder', name: 'Work' }]}
    onNavigateParent={navigate} onClose={close} onDownloadPackage={vi.fn()} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Mở thư mục Nested' })); expect(navigate).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button', { name: 'Work' }));
  expect(navigate).toHaveBeenCalledWith('real-folder'); expect(close).toHaveBeenCalledTimes(1);
});

it('does not collapse a real subfolder, a batch root, or the original root after a package rename', () => {
  expect(archiveRootPath(file, tree)).toBe('Project');
  expect(archiveRootPath({ ...file, archiveKind: 'batch' }, tree)).toBe('');
  expect(archiveRootPath({ ...file, name: 'Renamed' }, tree)).toBe('');
  expect(archiveRootPath(file, [dir('sub', 'Actual subfolder', '')])).toBe('');
  expect(archiveRootPath({ ...file, name: 'Project.zip' }, [dir('root', 'Project.zip', '')])).toBe('Project.zip');
});

it('keeps multiple batch roots and empty uploaded folders in the original hierarchy', async () => {
  vi.mocked(driveApi.getArchiveTree).mockResolvedValueOnce([dir('a', 'Alpha', ''), dir('b', 'Beta', ''),
    member('a-note', 'Alpha/note.txt', 'Alpha'), member('b-note', 'Beta/note.txt', 'Beta')]);
  const view = render(<ArchiveBrowser file={{ ...file, archiveKind: 'batch' }} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  expect(await screen.findByRole('button', { name: 'Mở thư mục Alpha' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Mở thư mục Beta' })).toBeInTheDocument();
  expect(screen.queryByText('note.txt')).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Mở thư mục Beta' }));
  fireEvent.click(screen.getByRole('button', { name: 'Tải note.txt' }));
  await waitFor(() => expect(driveApi.downloadArchiveMember).toHaveBeenCalledWith('package', 'b-note', 'note.txt'));
  vi.mocked(driveApi.getArchiveTree).mockResolvedValueOnce([dir('only', 'Project', '')]);
  view.rerender(<ArchiveBrowser file={{ ...file, id: 'empty-package' }} onClose={vi.fn()} onDownloadPackage={vi.fn()} />);
  expect(await screen.findByText('Thư mục này chưa có nội dung.')).toBeInTheDocument();
});
