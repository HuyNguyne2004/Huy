import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { DepartmentQuotaByProviderPanel } from './DepartmentQuotaByProviderPanel';
const api = vi.hoisted(() => ({ get: vi.fn(), adjust: vi.fn() }));
vi.mock('../api/tenantQueries', () => ({ getDepartmentQuotaAllocationsApi: api.get }));
vi.mock('../context/TenantAdminContext', () => ({ useTenantAdminContext: () => ({
  tenant: { id: 'tenant' }, handleAdjustDepartmentQuotaByProvider: api.adjust,
}) }));
const GB = 1024 ** 3;
const row = (id: string, granted: number, minimum: number) => ({ storageProviderId: id, storageProviderName: id,
  providerType: 'GoogleDrive', grantedBytes: granted * GB, allocatedToChildrenBytes: minimum * GB, usedBytes: 0,
  reducibleBytes: (granted - minimum) * GB, minTargetBytes: minimum * GB, maxTargetBytes: 100 * GB, tenantFreeBytes: 50 * GB });
const department = { id: 'department', name: 'Department' } as any;
beforeEach(() => { vi.resetAllMocks(); api.adjust.mockResolvedValue(true); });

it('blocks provider quota below employee/Kho chung commitments and allows the exact minimum', async () => {
  api.get.mockResolvedValue({ departmentId: 'department', minimumTotalQuotaBytes: 50 * GB, items: [row('Drive', 100, 50)] });
  render(<DepartmentQuotaByProviderPanel department={department} onClose={vi.fn()} />);
  const input = await screen.findByRole('spinbutton');
  fireEvent.change(input, { target: { value: '20' } });
  expect(screen.getByRole('button', { name: /Lưu thay đổi/ })).toBeDisabled();
  expect(api.adjust).not.toHaveBeenCalled();
  fireEvent.change(input, { target: { value: '50' } });
  fireEvent.click(screen.getByRole('button', { name: /Lưu thay đổi/ }));
  await waitFor(() => expect(api.adjust).toHaveBeenCalledWith('department', [
    { storageProviderId: 'Drive', expectedGrantedBytes: 100 * GB, targetBytes: 50 * GB },
  ]));
});

it('blocks combined provider reductions below the department-wide protected budget', async () => {
  api.get.mockResolvedValue({ departmentId: 'department', minimumTotalQuotaBytes: 80 * GB,
    items: [row('Drive A', 50, 30), row('Drive B', 50, 30)] });
  render(<DepartmentQuotaByProviderPanel department={department} onClose={vi.fn()} />);
  await screen.findAllByRole('spinbutton');
  const inputs = screen.getAllByRole('spinbutton');
  fireEvent.change(inputs[0], { target: { value: '35' } });
  expect(screen.getByRole('button', { name: /Lưu thay đổi/ })).toBeEnabled();
  fireEvent.change(inputs[1], { target: { value: '35' } });
  expect(screen.getByRole('button', { name: /Lưu thay đổi/ })).toBeDisabled();
  expect(screen.getByRole('alert')).toHaveTextContent('tổng hạn mức');
  expect(api.adjust).not.toHaveBeenCalled();
});
