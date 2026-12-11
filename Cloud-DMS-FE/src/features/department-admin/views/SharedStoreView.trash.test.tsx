import { beforeEach, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { SharedStoreView } from './SharedStoreView';
import { folderApi } from '@/features/drive/api/folderApi';

// Thùng rác phòng ban = thùng rác Kho chung, có mục riêng trên sidebar (nav 'trash').
// Kho chung không còn tab "Thùng rác" thứ hai, chỉ có nút dẫn sang nav đó.

const auth = vi.hoisted(() => ({ user: { id: 'manager', role: 'DepartmentAdmin', departmentId: 'department' } }));
const app = vi.hoisted(() => ({ setActiveNav: vi.fn() }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => auth }));
vi.mock('@/context/AppContext', () => ({ useOptionalAppContext: () => app }));
vi.mock('../context/DepartmentContext', () => ({ useDepartment: () => ({ departmentId: 'department' }) }));
vi.mock('@/services/upload/large/UploadManagerContext', () => ({ useUploadManager: () => ({
  enqueueLarge: vi.fn(), reportPendingCount: vi.fn(), registerRegularUpload: vi.fn(),
}) }));
vi.mock('@/features/document-submission', () => ({ useDocumentModals: () => ({}), DocumentModalsContainer: () => null,
  DocumentContextMenu: () => null,
}));
vi.mock('@/features/drive/api/folderApi', () => ({ folderApi: { getRoot: vi.fn(), getChildren: vi.fn() } }));
vi.mock('@/features/drive/api/driveTrashApi', () => ({ driveTrashApi: { getTrash: vi.fn() } }));
vi.mock('@/features/drive/api/driveApi', () => ({ formatBytes: (size: number) => `${size} B`, driveApi: {} }));

import { driveTrashApi } from '@/features/drive/api/driveTrashApi';

beforeEach(() => {
  vi.resetAllMocks();
  auth.user.role = 'DepartmentAdmin'; auth.user.departmentId = 'department';
  vi.mocked(folderApi.getRoot).mockResolvedValue({ folders: [], files: [], breadcrumb: [], isReadOnly: false });
});

it('không còn tab thùng rác riêng trong Kho chung và không tự nạp thùng rác', async () => {
  render(<SharedStoreView />);
  await screen.findByText('Kho chung phòng ban');
  expect(screen.queryByRole('button', { name: 'Thùng rác' })).not.toBeInTheDocument();
  expect(driveTrashApi.getTrash).not.toHaveBeenCalled();
});

it('nút "Thùng rác phòng ban" dẫn sang nav trash của sidebar', async () => {
  render(<SharedStoreView />);
  fireEvent.click(await screen.findByRole('button', { name: 'Thùng rác phòng ban' }));
  expect(app.setActiveNav).toHaveBeenCalledWith('trash');
});

it('ẩn nút thùng rác phòng ban với người không phải Trưởng phòng của phòng đó', async () => {
  auth.user.role = 'Employee';
  render(<SharedStoreView />);
  await screen.findByText('Kho chung phòng ban');
  expect(screen.queryByRole('button', { name: 'Thùng rác phòng ban' })).not.toBeInTheDocument();
});
