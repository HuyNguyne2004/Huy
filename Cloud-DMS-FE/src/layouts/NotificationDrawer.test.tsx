import React from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { NotificationDrawer } from './NotificationDrawer';
import { NotificationDto } from '@/features/notifications';

const sampleItems: NotificationDto[] = [
  {
    id: 'n-inc',
    title: '[Tăng quota cá nhân] 10 GB',
    content: 'Dung lượng lưu trữ cá nhân của bạn đã được tăng: 5 GB → 10 GB (+5 GB).',
    type: 'QuotaIncreased',
    isRead: false,
    createdAt: new Date().toISOString(),
  },
  {
    id: 'n-dec',
    title: '[Giảm quota phòng ban] Kỹ thuật',
    content: 'Dung lượng phòng ban đã giảm 2 GB.',
    type: 'QuotaDecreased',
    isRead: true,
    createdAt: new Date().toISOString(),
  },
  {
    id: 'n-req',
    title: 'Yêu cầu xin tăng quota mới',
    content: 'Nhân viên A xin thêm +2 GB.',
    type: 'QuotaRequest',
    isRead: false,
    createdAt: new Date().toISOString(),
    relatedQuotaRequestId: 'req-123',
  },
  {
    id: 'n-gen',
    title: 'Bàn giao quyền sở hữu',
    content: 'Bạn vừa nhận quyền từ người dùng khác.',
    type: 'HandoverReceived',
    isRead: false,
    createdAt: new Date().toISOString(),
  },
];

describe('NotificationDrawer', () => {
  it('renders quota tags and filters properly across Tất cả, Chưa đọc, Quota & Duyệt', () => {
    render(
      <NotificationDrawer
        isOpen
        onClose={vi.fn()}
        items={sampleItems}
        isLoading={false}
        hasMore={false}
        onLoadMore={vi.fn()}
        onItemClick={vi.fn()}
        onDeleteItem={vi.fn()}
        onNavigate={vi.fn()}
        onMarkAllRead={vi.fn()}
      />
    );

    expect(screen.getByText('Tăng Quota')).toBeInTheDocument();
    expect(screen.getByText('Giảm Quota')).toBeInTheDocument();
    expect(screen.getByText('Yêu Cầu Quota')).toBeInTheDocument();
    expect(screen.getByText('Bàn Giao Quyền')).toBeInTheDocument();

    // Filter Quota & Duyệt -> 3 quota items, hides HandoverReceived
    fireEvent.click(screen.getByRole('button', { name: /Quota & Duyệt \(3\)/i }));
    expect(screen.getByText('[Tăng quota cá nhân] 10 GB')).toBeInTheDocument();
    expect(screen.getByText('[Giảm quota phòng ban] Kỹ thuật')).toBeInTheDocument();
    expect(screen.queryByText('Bàn giao quyền sở hữu')).not.toBeInTheDocument();

    // Filter Chưa đọc -> 3 unread items, hides read QuotaDecreased
    fireEvent.click(screen.getByRole('button', { name: /Chưa đọc \(3\)/i }));
    expect(screen.queryByText('[Giảm quota phòng ban] Kỹ thuật')).not.toBeInTheDocument();
    expect(screen.getByText('Bàn giao quyền sở hữu')).toBeInTheDocument();
  });

  it('marks unread items read and invokes onNavigate for any clicked notification', () => {
    const onItemClick = vi.fn();
    const onNavigate = vi.fn();

    render(
      <NotificationDrawer
        isOpen
        onClose={vi.fn()}
        items={sampleItems}
        isLoading={false}
        hasMore={false}
        onLoadMore={vi.fn()}
        onItemClick={onItemClick}
        onDeleteItem={vi.fn()}
        onNavigate={onNavigate}
        onMarkAllRead={vi.fn()}
      />
    );

    // Unread click triggers both mark-read and navigate
    fireEvent.click(screen.getByText('[Tăng quota cá nhân] 10 GB'));
    expect(onItemClick).toHaveBeenCalledWith('n-inc');
    expect(onNavigate).toHaveBeenCalledWith(expect.objectContaining({ id: 'n-inc' }));

    onItemClick.mockClear();
    onNavigate.mockClear();

    // Already-read click navigates without re-marking read
    fireEvent.click(screen.getByText('[Giảm quota phòng ban] Kỹ thuật'));
    expect(onItemClick).not.toHaveBeenCalled();
    expect(onNavigate).toHaveBeenCalledWith(expect.objectContaining({ id: 'n-dec' }));
  });
});
