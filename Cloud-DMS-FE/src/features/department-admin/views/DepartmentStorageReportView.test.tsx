import React from 'react';
import { beforeEach, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { DepartmentStorageReportView } from './DepartmentStorageReportView';
import { DepartmentInfo } from '../types';
const api = vi.hoisted(() => ({ report: vi.fn() }));
vi.mock('@/features/tenants/api/fileApi', () => ({ getDepartmentStorageReportApi: api.report, downloadTenantFileApi: vi.fn(), deleteTenantFileApi: vi.fn() }));
vi.mock('@/services/upload/large/UploadManagerContext', () => ({ useUploadManager: () => ({ enqueueLarge: vi.fn(), reportPendingCount: 0 }) }));
const response = (page = 1) => ({ summary: { activeFileCount: 37, activeFileBytes: 2000, quotaBytes: 5000, usedBytes: 1000,
  availableBytes: 4000, usagePercentage: 20, providers: [{ id: 'p1', name: 'Drive A' }, { id: 'p2', name: 'Drive B' }] },
  totalCount: 26, hasMore: page === 1, pageNumber: page, pageSize: 20,
  categoryCounts: { all: 26, docs: 26 }, uploaders: [{ id: 'owner', name: 'Same name' }],
  files: [{ id: 'file-' + page, name: 'page-' + page + '.txt', ownerId: 'owner', ownerName: 'Same name',
    sizeBytes: page === 1 ? 10 : 50, contentType: 'application/zip', archiveKind: 'file', createdAt: '2026-12-01', scanStatus: 'Clean' }] });
const renderReport = () => render(<DepartmentStorageReportView department={{ id: 'dept', name: 'Dept' } as DepartmentInfo} onBackToHub={vi.fn()} />);
beforeEach(() => { vi.resetAllMocks(); api.report.mockImplementation(async (_id, params) => response(params.pageNumber)); });

it('keeps department totals independent of the visible page and uses real providers', async () => {
  renderReport(); await screen.findByText('page-1.txt');
  expect(screen.getByText('37')).toBeInTheDocument(); expect(screen.getByText('1000 B')).toBeInTheDocument();
  expect(screen.getByText('Drive A, Drive B')).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Trang sau' })); await screen.findByText('page-2.txt');
  expect(screen.getByText('37')).toBeInTheDocument(); expect(screen.getByText('1000 B')).toBeInTheDocument();
  expect(api.report).toHaveBeenLastCalledWith('dept', expect.objectContaining({ pageNumber: 2 }));
  expect(screen.getByRole('button', { name: 'Xuất CSV trang hiện tại' })).toBeInTheDocument();
});

it('sends owner IDs and sort filters to the server and resets pagination', async () => {
  renderReport(); await screen.findByText('page-1.txt');
  fireEvent.click(screen.getByRole('button', { name: 'Trang sau' })); await screen.findByText('page-2.txt');
  fireEvent.change(screen.getByText('Tất cả người tải lên').closest('select')!, { target: { value: 'owner' } });
  await waitFor(() => expect(api.report).toHaveBeenLastCalledWith('dept', expect.objectContaining({ ownerId: 'owner', pageNumber: 1 })));
  await screen.findByText('page-1.txt');
  fireEvent.change(screen.getByDisplayValue('Mới nhất trước'), { target: { value: 'size_desc' } });
  await waitFor(() => expect(api.report).toHaveBeenLastCalledWith('dept', expect.objectContaining({ sortOrder: 'size_desc', pageNumber: 1 })));
});

it('preserves zero quota and empty provider information without made-up values', async () => {
  const empty = response(); empty.summary = { ...empty.summary, quotaBytes: 0, usedBytes: 0, availableBytes: 0, usagePercentage: 0, activeFileCount: 0, providers: [] };
  empty.files = []; api.report.mockResolvedValue(empty);
  renderReport(); await screen.findByText('Chưa có kho lưu trữ');
  expect(screen.getByText('trên tổng 0 B khả dụng')).toBeInTheDocument();
  expect(screen.queryByText('Google Drive Primary')).not.toBeInTheDocument();
});

it('shows an unavailable state and allows retry instead of displaying fabricated totals', async () => {
  api.report.mockRejectedValueOnce(new Error('offline'));
  renderReport(); expect(await screen.findByRole('alert')).toHaveTextContent('Không thể tải báo cáo');
  expect(screen.queryByText('Google Drive Primary')).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Thử lại' }));
  await screen.findByText('page-1.txt'); expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});
