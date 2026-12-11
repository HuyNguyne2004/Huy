import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { ExtendRetentionModal } from './ExtendRetentionModal';
import { documentApi } from '../api/documentApi';

vi.mock('../api/documentApi', () => ({
  documentApi: {
    getDocumentDetails: vi.fn(),
    extendRetention: vi.fn(),
    updateRetention: vi.fn(),
  },
}));

describe('ExtendRetentionModal (Simplified Uploader Retention Adjustment)', () => {
  const futureDate = new Date();
  futureDate.setDate(futureDate.getDate() + 30);

  const mockDetails = {
    fileId: 'file-123',
    fileName: 'skills-lock.json',
    expiresAt: futureDate.toISOString(),
  } as any;

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('renders current remaining days and preview without "Chênh lệch" label', () => {
    render(
      <ExtendRetentionModal
        isOpen={true}
        details={mockDetails}
        onClose={vi.fn()}
      />
    );

    expect(screen.getByText('Điều Chỉnh Thời Hạn Lưu Trữ')).toBeTruthy();
    expect(screen.getByText('skills-lock.json')).toBeTruthy();
    expect(screen.getByText(/Hạn hiện tại/i)).toBeTruthy();
    expect(screen.getByText(/Sau khi gia hạn/i)).toBeTruthy();
    expect(screen.queryByText(/Chênh lệch/i)).toBeNull();
  });

  it('allows switching units (ngày, tháng, năm) and submits extension', async () => {
    const onClose = vi.fn();
    const onSuccess = vi.fn();
    vi.mocked(documentApi.extendRetention).mockResolvedValueOnce({ success: true } as any);

    render(
      <ExtendRetentionModal
        isOpen={true}
        details={mockDetails}
        onClose={onClose}
        onSuccess={onSuccess}
      />
    );

    const input = screen.getByLabelText(/Thời gian muốn gia hạn thêm:/i) as HTMLInputElement;
    fireEvent.change(input, { target: { value: '2' } });

    const select = screen.getByLabelText(/Đơn vị thời gian/i) as HTMLSelectElement;
    fireEvent.change(select, { target: { value: 'months' } });

    const submitBtn = screen.getByRole('button', { name: /Xác nhận gia hạn/i });
    fireEvent.click(submitBtn);

    await waitFor(() => {
      expect(documentApi.extendRetention).toHaveBeenCalledWith(
        expect.objectContaining({
          fileId: 'file-123',
          additionalDays: expect.any(Number),
        })
      );
      expect(onSuccess).toHaveBeenCalled();
      expect(onClose).toHaveBeenCalled();
    });
  });

  it('switches to reduce mode and calls updateRetention with new date', async () => {
    const onClose = vi.fn();
    const onSuccess = vi.fn();
    vi.mocked(documentApi.updateRetention).mockResolvedValueOnce({ success: true } as any);

    render(
      <ExtendRetentionModal
        isOpen={true}
        details={mockDetails}
        onClose={onClose}
        onSuccess={onSuccess}
      />
    );

    const reduceTab = screen.getByRole('button', { name: /Rút ngắn hạn/i });
    fireEvent.click(reduceTab);

    expect(screen.getByText(/Thời gian muốn rút ngắn:/i)).toBeTruthy();
    expect(screen.getByText(/Sau khi rút ngắn/i)).toBeTruthy();

    const input = screen.getByLabelText(/Thời gian muốn rút ngắn:/i) as HTMLInputElement;
    fireEvent.change(input, { target: { value: '10' } });

    const select = screen.getByLabelText(/Đơn vị thời gian/i) as HTMLSelectElement;
    fireEvent.change(select, { target: { value: 'days' } });

    const submitBtn = screen.getByRole('button', { name: /Xác nhận rút ngắn/i });
    fireEvent.click(submitBtn);

    await waitFor(() => {
      expect(documentApi.updateRetention).toHaveBeenCalledWith(
        expect.objectContaining({
          fileId: 'file-123',
          expiresAtUtc: expect.any(String),
        })
      );
      expect(onSuccess).toHaveBeenCalled();
    });
  });

  it('prevents shortening past current date (less than 1 day remaining)', async () => {
    render(
      <ExtendRetentionModal
        isOpen={true}
        details={mockDetails} // expires in 30 days
        onClose={vi.fn()}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /Rút ngắn hạn/i }));

    const input = screen.getByLabelText(/Thời gian muốn rút ngắn:/i);
    fireEvent.change(input, { target: { value: '10' } });

    const select = screen.getByLabelText(/Đơn vị thời gian/i);
    fireEvent.change(select, { target: { value: 'years' } }); // 10 years > 30 days remaining

    fireEvent.click(screen.getByRole('button', { name: /Xác nhận rút ngắn/i }));

    await waitFor(() => {
      expect(screen.getByText(/Thời hạn sau khi rút ngắn phải còn lại ít nhất 1 ngày/i)).toBeTruthy();
      expect(documentApi.updateRetention).not.toHaveBeenCalled();
    });
  });
});
