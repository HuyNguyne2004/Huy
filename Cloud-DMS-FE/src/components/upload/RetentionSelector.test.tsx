import React from 'react';
import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import {
  RetentionSelector,
  RetentionBadge,
  clampRetentionDays,
  getRetentionBadgeInfo,
} from './RetentionSelector';
import { UploadRetentionConfirmModal } from './UploadRetentionConfirmModal';

describe('RetentionSelector & UploadRetentionConfirmModal', () => {
  it('renders preset options and switches value cleanly', () => {
    const onChange = vi.fn();
    render(<RetentionSelector value={30} onChange={onChange} />);

    expect(screen.getByText('7 ngày')).toBeTruthy();
    expect(screen.getByText('30 ngày (Mặc định)')).toBeTruthy();
    expect(screen.getByText('90 ngày (3 tháng)')).toBeTruthy();
    expect(screen.getByText('365 ngày (1 năm)')).toBeTruthy();

    fireEvent.click(screen.getByText('90 ngày (3 tháng)'));
    expect(onChange).toHaveBeenCalledWith(90);
  });

  it('clamps retention days between 1 and 3650', () => {
    expect(clampRetentionDays(0)).toBe(1);
    expect(clampRetentionDays(-10)).toBe(1);
    expect(clampRetentionDays(5000)).toBe(3650);
    expect(clampRetentionDays(180)).toBe(180);
  });

  it('computes retention badge tone for expired, urgent, warning and normal', () => {
    const now = Date.now();
    const expired = getRetentionBadgeInfo(new Date(now - 3600_000).toISOString());
    const urgent = getRetentionBadgeInfo(new Date(now + 2 * 86_400_000).toISOString());
    const warning = getRetentionBadgeInfo(new Date(now + 5 * 86_400_000).toISOString());
    const normal = getRetentionBadgeInfo(new Date(now + 20 * 86_400_000).toISOString());

    expect(expired?.tone).toBe('expired');
    expect(urgent?.tone).toBe('urgent');
    expect(warning?.tone).toBe('warning');
    expect(normal?.tone).toBe('normal');

    const { container } = render(<RetentionBadge expiresAt={new Date(now + 2 * 86_400_000).toISOString()} />);
    expect(container.textContent).toContain('Còn');
  });

  it('confirms upload with default 30 days or user-selected preset and replace option', () => {
    const onConfirm = vi.fn();
    const onCancel = vi.fn();
    render(
      <UploadRetentionConfirmModal
        isOpen={true}
        fileCount={2}
        totalBytes={2048}
        fileNames={['a.pdf', 'b.docx']}
        replaceCount={1}
        targetLabel="Kho cá nhân"
        onConfirm={onConfirm}
        onCancel={onCancel}
      />
    );

    fireEvent.click(screen.getByText('7 ngày'));
    const checkbox = screen.getByRole('checkbox');
    fireEvent.click(checkbox);
    fireEvent.click(screen.getByRole('button', { name: /Xác nhận tải lên \(7 ngày\)/i }));

    expect(onConfirm).toHaveBeenCalledWith(7, true);
  });

  it('respects custom max retention policy when clamping', () => {
    expect(clampRetentionDays(2000, 1825)).toBe(1825);
    expect(clampRetentionDays(500, 1825)).toBe(500);
  });
});
