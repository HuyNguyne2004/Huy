import React from 'react';
import { describe, expect, it, vi, beforeEach } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { Sidebar } from '@/layouts/Sidebar';
import { ToastContainer } from '@/components/common/Toast';
import { PendingQuotaBanner } from './PendingQuotaBanner';
import { QuotaHistoryTable } from './QuotaHistoryTable';

const mockUseAuth = vi.hoisted(() => vi.fn());
vi.mock('@/context/AuthContext', () => ({
  useAuth: () => mockUseAuth(),
}));

const mockGetHistory = vi.hoisted(() => vi.fn());
vi.mock('../api/quotaApi', () => ({
  quotaApi: {
    getHistory: mockGetHistory,
  },
}));

describe('Quota UX Enhancements', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('Sidebar renders TenantAdmin quota menu item and live pending badge across approver roles', () => {
    mockUseAuth.mockReturnValue({
      user: { id: 'ta-1', role: 'TenantAdmin', fullName: 'Tenant Admin', email: 'ta@org.com' },
      logout: vi.fn(),
    });

    const onSelectNav = vi.fn();
    render(
      <Sidebar
        activeNav="hub"
        onSelectNav={onSelectNav}
        isMobileOpen={false}
        onCloseMobile={vi.fn()}
        pendingQuotaCount={4}
      />
    );

    expect(screen.getByText('Hạn mức & Duyệt Quota')).toBeInTheDocument();
    expect(screen.getByTestId('sidebar-quota-badge')).toHaveTextContent('4');

    fireEvent.click(screen.getByText('Hạn mức & Duyệt Quota'));
    expect(onSelectNav).toHaveBeenCalledWith('quota-requests');

    // DepartmentAdmin sees badge on 'Hạn mức & Quota'
    mockUseAuth.mockReturnValue({
      user: { id: 'da-1', role: 'DepartmentAdmin', departmentId: 'd-1', fullName: 'Dept Lead', email: 'da@org.com' },
      logout: vi.fn(),
    });

    render(
      <Sidebar
        activeNav="hub"
        onSelectNav={vi.fn()}
        isMobileOpen={false}
        onCloseMobile={vi.fn()}
        pendingQuotaCount={120}
      />
    );
    expect(screen.getByText('Hạn mức & Quota')).toBeInTheDocument();
    expect(screen.getAllByTestId('sidebar-quota-badge').at(-1)).toHaveTextContent('99+');
  });

  it('PendingQuotaBanner hides when count <= 0 and triggers CTA when count > 0', () => {
    const onAction = vi.fn();
    const { rerender, container } = render(
      <PendingQuotaBanner count={0} onAction={onAction} />
    );
    expect(container.firstChild).toBeNull();

    rerender(<PendingQuotaBanner count={3} onAction={onAction} />);
    expect(screen.getByTestId('pending-quota-banner')).toHaveTextContent('3 yêu cầu');
    fireEvent.click(screen.getByRole('button', { name: /Duyệt ngay/i }));
    expect(onAction).toHaveBeenCalledTimes(1);
  });

  it('ToastContainer executes action button and dismisses toast', () => {
    const onAction = vi.fn();
    const onDismiss = vi.fn();
    render(
      <ToastContainer
        toasts={[
          {
            id: 't-1',
            type: 'info',
            message: 'Yêu cầu quota mới',
            actionLabel: 'Duyệt ngay',
            onAction,
          },
        ]}
        onDismiss={onDismiss}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: 'Duyệt ngay' }));
    expect(onAction).toHaveBeenCalledTimes(1);
    expect(onDismiss).toHaveBeenCalledWith('t-1');
  });

  it('QuotaHistoryTable maps accountFullName, ManualAdjusted/Approved badges, and auto-scales MB/GB', async () => {
    const mb = 1024 * 1024;
    const gb = 1024 * mb;

    mockGetHistory.mockResolvedValue({
      items: [
        {
          id: 'h-1',
          accountId: 'u-1',
          accountFullName: 'Nguyễn Văn An',
          accountEmail: 'an@org.com',
          eventType: 'ManualAdjusted',
          oldQuotaBytes: 512 * mb,
          newQuotaBytes: 2 * gb,
          note: 'Cập nhật trực tiếp',
          occurredAt: new Date().toISOString(),
        },
        {
          id: 'h-2',
          accountId: 'u-2',
          accountFullName: 'Trần Thị Bình',
          accountEmail: 'binh@org.com',
          eventType: 'Approved',
          oldQuotaBytes: 2 * gb,
          newQuotaBytes: 3 * gb,
          note: 'Đã duyệt',
          occurredAt: new Date().toISOString(),
        },
      ],
      totalCount: 2,
      pageNumber: 1,
      totalPages: 1,
      hasPreviousPage: false,
      hasNextPage: false,
    });

    render(<QuotaHistoryTable />);

    await waitFor(() => {
      expect(screen.getByText('Nguyễn Văn An')).toBeInTheDocument();
    });

    expect(screen.getByText('Điều chỉnh trực tiếp')).toBeInTheDocument();
    expect(screen.getByText('Đã phê duyệt')).toBeInTheDocument();
    expect(screen.getByText('512.0 MB')).toBeInTheDocument();
    expect(screen.getByText('+1.5 GB')).toBeInTheDocument();
    expect(screen.getByText('+1.0 GB')).toBeInTheDocument();
  });
});
