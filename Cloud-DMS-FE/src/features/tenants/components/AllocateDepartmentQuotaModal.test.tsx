import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi, beforeEach } from 'vitest';
import { AllocateDepartmentQuotaModal } from './AllocateDepartmentQuotaModal';
import type { Department } from '@/features/tenants/types';

const mockHandleAllocate = vi.fn();
const limits = vi.hoisted(() => ({ get: vi.fn() }));
vi.mock('../api/tenantQueries', () => ({ getDepartmentQuotaAllocationsApi: limits.get }));

const GB = 1024 ** 3;
const MB = 1024 ** 2;

let mockTenant = {
  id: 'tenant-1',
  name: 'Acme',
  status: 'ACTIVE' as const,
  plan: 'ENTERPRISE PLAN' as const,
  contactEmail: 'ta@acme.com',
  createdAt: '2026-01-01',
  licenseUsed: 5,
  licenseLimit: 100,
  departmentsCount: 1,
  diskUsedTB: 0,
  diskAllocatedTB: 0.02,
  filesCount: 0,
  directoriesCount: 0,
  storageQuotaBytes: 20 * GB,
  allocatedToDepartmentsBytes: 300 * MB,
  unallocatedBytes: 20 * GB - 300 * MB,
  allocations: [
    {
      allocationId: 'alloc-p3',
      storageProviderId: 'prov-3',
      storageProviderName: 'Google Drive Primary 3',
      storageProviderType: 1,
      grantedBytes: 10 * GB,
      allocatedToChildrenBytes: 300 * MB,
      usedBytes: 153.6 * MB,
    },
    {
      allocationId: 'alloc-p1',
      storageProviderId: 'prov-1',
      storageProviderName: 'Google Drive Primary',
      storageProviderType: 1,
      grantedBytes: 10 * GB,
      allocatedToChildrenBytes: 0,
      usedBytes: 0,
    },
  ],
};

vi.mock('@/features/tenants/context/TenantAdminContext', () => ({
  useTenantAdminContext: () => ({
    tenant: mockTenant,
    handleAllocateDepartmentQuota: mockHandleAllocate,
  }),
}));

describe('AllocateDepartmentQuotaModal', () => {
  const sampleDepartment: Department = {
    id: 'dept-1',
    name: 'Huy123',
    headCount: 2,
    lead: 'Huy Nguyen',
    allocatedStorageGB: 0.29,
    storageQuotaBytes: 300 * MB,
    storageUsedBytes: Math.round(153.6 * MB),
    allocations: [
      {
        allocationId: 'dept-alloc-3',
        storageProviderId: 'prov-3',
        storageProviderName: 'Google Drive Primary 3',
        storageProviderType: 1,
        grantedBytes: 300 * MB,
        allocatedToChildrenBytes: Math.round(153.6 * MB),
        usedBytes: 0,
      },
    ],
  };

  beforeEach(() => {
    mockHandleAllocate.mockReset().mockResolvedValue(true);
    limits.get.mockReset().mockResolvedValue({ departmentId: 'dept-1', totalGrantedBytes: 300 * MB,
      minimumTotalQuotaBytes: Math.round(153.6 * MB), items: [{ storageProviderId: 'prov-3', grantedBytes: 300 * MB,
        reducibleBytes: 300 * MB - Math.round(153.6 * MB), minTargetBytes: Math.round(153.6 * MB) }] });
  });

  it('blocks taking employee and Kho chung commitments back, but permits the exact floor', async () => {
    limits.get.mockResolvedValue({ departmentId: 'dept-1', totalGrantedBytes: 100 * GB, minimumTotalQuotaBytes: 50 * GB,
      items: [{ storageProviderId: 'prov-1', grantedBytes: 100 * GB, reducibleBytes: 50 * GB, minTargetBytes: 50 * GB }] });
    render(<AllocateDepartmentQuotaModal isOpen onClose={vi.fn()} department={{ ...sampleDepartment,
      storageQuotaBytes: 100 * GB, allocatedStorageGB: 100, storageUsedBytes: 0, allocations: [] }} />);
    await waitFor(() => expect(limits.get).toHaveBeenCalled());
    const input = screen.getByRole('spinbutton');
    fireEvent.change(input, { target: { value: '20' } });
    await waitFor(() => expect(screen.getByRole('button', { name: /Xác nhận cấp Quota/i })).toBeDisabled());
    expect(mockHandleAllocate).not.toHaveBeenCalled();
    fireEvent.change(input, { target: { value: '50' } });
    await waitFor(() => expect(screen.getByRole('button', { name: /Xác nhận cấp Quota/i })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: /Xác nhận cấp Quota/i }));
    await waitFor(() => expect(mockHandleAllocate).toHaveBeenCalledWith('dept-1', 50 * GB, true, undefined));
  });

  it('does not permit reductions when the current protected limits cannot be loaded', async () => {
    limits.get.mockResolvedValue(null);
    render(<AllocateDepartmentQuotaModal isOpen onClose={vi.fn()} department={{ ...sampleDepartment,
      storageQuotaBytes: 100 * GB, allocatedStorageGB: 100, storageUsedBytes: 0, allocations: [] }} />);
    fireEvent.change(screen.getByRole('spinbutton'), { target: { value: '20' } });
    expect(await screen.findByText('Không tải được giới hạn thu hồi.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Xác nhận cấp Quota/i })).toBeDisabled();
    expect(mockHandleAllocate).not.toHaveBeenCalled();
  });

  it('initializes exact MB unit for sub-1GB department quota and lets user select a specific Drive source', async () => {
    render(
      <AllocateDepartmentQuotaModal
        isOpen
        onClose={vi.fn()}
        department={sampleDepartment}
      />
    );

    // 300 MB không bị làm tròn thành 0.29 GB
    const numInput = screen.getByRole('spinbutton') as HTMLInputElement;
    expect(Number(numInput.value)).toBe(300);

    // Chọn nguồn "Google Drive Primary" (còn 10 GB) bằng cách click nút Drive trong danh sách
    fireEvent.click(screen.getByRole('button', { name: /Google Drive Primary\s+còn 10\.0 GB/i }));

    // Kiểm tra dropdown đồng bộ theo lựa chọn
    const providerSelect = screen.getByLabelText(/Chỉ định Nguồn Lưu Trữ/i) as HTMLSelectElement;
    expect(providerSelect.value).toBe('prov-1');

    // Nhập hạn mức mới 5 GB
    fireEvent.click(screen.getByRole('button', { name: '10 GB' }));
    fireEvent.change(numInput, { target: { value: '5' } });

    expect(screen.getByText(/Sẽ cấp thêm/i)).toHaveTextContent('Google Drive Primary');

    fireEvent.click(screen.getByRole('button', { name: /Xác nhận cấp Quota/i }));

    await waitFor(() => {
      expect(mockHandleAllocate).toHaveBeenCalledWith('dept-1', 5 * GB, true, 'prov-1');
    });
  });

  it('submits undefined storageProviderId when automatic FIFO mode is selected', async () => {
    render(
      <AllocateDepartmentQuotaModal
        isOpen
        onClose={vi.fn()}
        department={sampleDepartment}
      />
    );

    const providerSelect = screen.getByLabelText(/Chỉ định Nguồn Lưu Trữ/i) as HTMLSelectElement;
    expect(providerSelect.value).toBe('');

    fireEvent.click(screen.getByRole('button', { name: '10 GB' }));
    fireEvent.click(screen.getByRole('button', { name: /Xác nhận cấp Quota/i }));

    await waitFor(() => {
      expect(mockHandleAllocate).toHaveBeenCalledWith('dept-1', 10 * GB, true, undefined);
    });
  });

  it('blocks lowering total quota from a provider that does not hold enough department allocation', async () => {
    render(
      <AllocateDepartmentQuotaModal
        isOpen
        onClose={vi.fn()}
        department={sampleDepartment}
      />
    );

    // Chọn "Google Drive Primary" (phòng ban hiện có 0 MB trên Drive này)
    const providerSelect = screen.getByLabelText(/Chỉ định Nguồn Lưu Trữ/i);
    await waitFor(() => expect(limits.get).toHaveBeenCalled());
    fireEvent.change(providerSelect, { target: { value: 'prov-1' } });

    // Hạ từ 300 MB xuống 200 MB
    const numInput = screen.getByRole('spinbutton');
    fireEvent.change(numInput, { target: { value: '200' } });

    expect(screen.getByText(/Phòng ban chỉ đang có/i)).toHaveTextContent('0 MB');
    expect(screen.getByRole('button', { name: /Xác nhận cấp Quota/i })).toBeDisabled();
  });
});
