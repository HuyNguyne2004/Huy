import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import DepartmentFilesView from './DepartmentFilesView';
import { folderApi } from '@/features/drive/api/folderApi';
import { driveTrashApi } from '@/features/drive/api/driveTrashApi';
import * as tenantFileApi from '@/features/tenants/api/fileApi';

vi.mock('@/context/AuthContext', () => ({
  useAuth: () => ({ user: { id: 'test-user', departmentId: 'test-dept', role: 'DepartmentAdmin' } }),
}));

vi.mock('@/services/upload/large/UploadManagerContext', () => ({
  useUploadManager: () => ({
    tasks: [],
    startUpload: vi.fn(),
  }),
}));

vi.mock('@/features/tenants/api/fileApi', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/features/tenants/api/fileApi')>();
  return {
    ...actual,
    deleteTenantFileApi: vi.fn(),
  };
});

describe('DepartmentFilesView render verification', () => {
  it('renders DepartmentFilesView without throwing ReferenceError', () => {
    const mockDept = {
      id: 'test-dept',
      name: 'Phòng Kỹ thuật',
      tenantId: 'test-tenant',
      allocatedQuotaGB: 100,
      usedQuotaGB: 20,
    };

    expect(() => {
      render(
        <DepartmentFilesView
          department={mockDept as any}
          availableQuotaGB={80}
          initialTab="files"
        />
      );
    }).not.toThrow();
  });
});

describe('DepartmentFilesView handover folder actions', () => {
  const mockDept = {
    id: 'test-dept',
    name: 'Phòng Kỹ thuật',
    tenantId: 'test-tenant',
    allocatedQuotaGB: 100,
    usedQuotaGB: 20,
  };

  const pendingFolder = {
    id: 'handover-folder-1',
    name: '[Bàn giao] Nguyen Van A',
    parentFolderId: null,
    driveKind: 'Personal' as const,
    driveOwnerId: 'test-user',
    isPendingHandover: true,
    createdAt: '2026-11-29T00:00:00Z',
    updatedAt: '2026-11-29T00:00:00Z',
  };

  beforeEach(() => {
    vi.clearAllMocks();
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.spyOn(driveTrashApi, 'getTrash').mockResolvedValue([]);
    vi.spyOn(folderApi, 'getDriveChildren').mockResolvedValue({
      currentFolderId: null,
      breadcrumbs: [],
      folders: [pendingFolder],
      files: [],
    } as any);
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('calls folderApi.trashFolder (not deleteTenantFileApi) when deleting a handover folder', async () => {
    const trashSpy = vi.spyOn(folderApi, 'trashFolder').mockResolvedValue(undefined as any);
    const deleteFileMock = vi.mocked(tenantFileApi.deleteTenantFileApi);

    render(
      <DepartmentFilesView
        department={mockDept as any}
        availableQuotaGB={80}
        initialTab="files"
      />
    );

    const folderTitle = await screen.findByText('[Bàn giao] Nguyen Van A');
    const card = folderTitle.closest('div[class*="rounded"]') ?? folderTitle.parentElement?.parentElement;
    expect(card).not.toBeNull();

    const buttons = Array.from(card!.querySelectorAll('button')).filter(
      (btn) => !btn.textContent?.includes('Xác nhận tiếp nhận')
    );
    expect(buttons.length).toBeGreaterThan(0);
    fireEvent.click(buttons[buttons.length - 1]);

    const deleteMenuItem = await screen.findByText('Xóa thư mục');
    fireEvent.click(deleteMenuItem);

    await waitFor(() => {
      expect(trashSpy).toHaveBeenCalledWith('handover-folder-1');
    });
    expect(deleteFileMock).not.toHaveBeenCalled();
  });

  it('renders Chờ xác nhận and calls folderApi.confirmHandover when clicking Xác nhận tiếp nhận', async () => {
    const confirmSpy = vi.spyOn(folderApi, 'confirmHandover').mockResolvedValue({
      movedFiles: 2,
      movedFolders: 1,
      totalBytes: 1024,
    } as any);

    render(
      <DepartmentFilesView
        department={mockDept as any}
        availableQuotaGB={80}
        initialTab="files"
      />
    );

    expect(await screen.findByText('Chờ xác nhận')).toBeInTheDocument();
    const confirmBtn = screen.getByText('Xác nhận tiếp nhận');
    fireEvent.click(confirmBtn);

    await waitFor(() => {
      expect(confirmSpy).toHaveBeenCalledWith('handover-folder-1');
    });
  });
});
