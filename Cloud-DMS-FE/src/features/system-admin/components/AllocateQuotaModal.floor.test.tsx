import React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { AllocateQuotaModal } from './AllocateQuotaModal';

const api = vi.hoisted(() => ({ quota: vi.fn(), allocations: vi.fn(), available: vi.fn(), providers: vi.fn(), reduce: vi.fn() }));
vi.mock('../api/systemAdminQueries', () => ({ getTenantStorageQuotaApi: api.quota,
  getTenantQuotaAllocationsApi: api.allocations, getStorageProviderAvailableQuotaApi: api.available, getStorageProvidersApi: api.providers }));
vi.mock('../api/systemAdminCommands', () => ({ reduceTenantQuotaApi: api.reduce, addTenantQuotaApi: vi.fn() }));
const GB = 1024 ** 3;
const quota = (minimum = 50 * GB) => ({ storageQuotaBytes: 100 * GB, storageUsedBytes: 0,
  minimumQuotaBytes: minimum, allocatedToDepartmentsBytes: minimum, actualStorageUsedBytes: 0 });
const props = { isOpen: true, onClose: vi.fn(), tenantUser: { tenantId: 'tenant', fullName: 'Admin' } as any,
  providers: [], onSuccess: vi.fn() };

beforeEach(() => {
  vi.resetAllMocks();
  api.quota.mockResolvedValue(quota());
  api.providers.mockResolvedValue([]);
  api.allocations.mockResolvedValue({ allocations: [{ allocationId: 'allocation', storageProviderId: 'provider',
    storageProviderName: 'Drive', grantedBytes: 100 * GB, allocatedToChildrenBytes: 50 * GB, usedBytes: 0 }] });
});

it('prevents reducing more than the unallocated tenant balance through the alternate editor', async () => {
  render(<AllocateQuotaModal {...props} />);
  const open = await screen.findByRole('button', { name: 'Giảm' });
  await waitFor(() => expect(open).toBeEnabled()); fireEvent.click(open);
  const input = screen.getAllByRole('spinbutton').find(el => el.getAttribute('min') === '1')!;
  fireEvent.change(input, { target: { value: '80' } });
  expect(screen.getByRole('button', { name: 'Xác nhận' })).toBeDisabled();
  expect(api.reduce).not.toHaveBeenCalled();
  fireEvent.change(input, { target: { value: '50' } });
  expect(screen.getByRole('button', { name: 'Xác nhận' })).toBeEnabled();
});

it('rechecks the current floor before writing if another admin allocated quota after opening', async () => {
  api.quota.mockResolvedValueOnce(quota()).mockResolvedValue(quota(80 * GB));
  render(<AllocateQuotaModal {...props} />);
  const open = await screen.findByRole('button', { name: 'Giảm' });
  await waitFor(() => expect(open).toBeEnabled()); fireEvent.click(open);
  const input = screen.getAllByRole('spinbutton').find(el => el.getAttribute('min') === '1')!;
  fireEvent.change(input, { target: { value: '50' } });
  await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Xác nhận' })); });
  expect(await screen.findByText(/Không thể thu hồi quota đã cấp/)).toBeInTheDocument();
  expect(api.reduce).not.toHaveBeenCalled(); expect(props.onSuccess).not.toHaveBeenCalled();
});
