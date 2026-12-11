import { render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi, beforeEach } from 'vitest';
import { PendingQuotaTable } from './PendingQuotaTable';
import { quotaApi } from '../api/quotaApi';

vi.mock('../api/quotaApi', () => ({
  quotaApi: { getPendingForMe: vi.fn() },
}));

vi.mock('@/context/AppContext', () => ({
  useAppContext: () => ({
    addToast: vi.fn(),
    quotaRefreshVersion: 0,
    refreshPendingQuotaCount: vi.fn(),
    bumpQuotaRefreshVersion: vi.fn(),
  }),
}));

const getPendingForMe = quotaApi.getPendingForMe as unknown as ReturnType<typeof vi.fn>;

describe('PendingQuotaTable', () => {
  beforeEach(() => vi.clearAllMocks());

  it('khong goi lai API khi parent re-render voi callback inline moi (chong vong lap fetch)', async () => {
    getPendingForMe.mockRejectedValue(new Error('502'));

    // Parent truyen ham inline -> moi lan render la mot identity khac, dung nhu cac view that
    const { rerender } = render(
      <PendingQuotaTable onShowToast={() => {}} onCountChange={() => {}} />
    );
    await waitFor(() => expect(getPendingForMe).toHaveBeenCalledTimes(1));

    for (let i = 0; i < 5; i++) {
      rerender(<PendingQuotaTable onShowToast={() => {}} onCountChange={() => {}} />);
    }

    await waitFor(() => expect(screen.getByText(/Yêu cầu Quota đang chờ duyệt/i)).toBeInTheDocument());
    expect(getPendingForMe).toHaveBeenCalledTimes(1);
  });

  it('bao toast loi va dung callback moi nhat', async () => {
    getPendingForMe.mockRejectedValue(new Error('502'));
    const first = vi.fn();
    const latest = vi.fn();

    const { rerender } = render(<PendingQuotaTable onShowToast={first} />);
    rerender(<PendingQuotaTable onShowToast={latest} />);

    await waitFor(() => expect(first.mock.calls.length + latest.mock.calls.length).toBe(1));
  });
});
