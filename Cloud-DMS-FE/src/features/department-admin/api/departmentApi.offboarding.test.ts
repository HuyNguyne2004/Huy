import { beforeEach, expect, it, vi } from 'vitest';
import apiClient from '@/api/axiosClient';
import { departmentApi } from './departmentApi';

vi.mock('@/api/axiosClient', () => ({ default: { post: vi.fn() } }));
beforeEach(() => vi.resetAllMocks());

it('sends the supplied replay key as an HTTP header and unwraps the stored operation result', async () => {
  const payload = { employeeId: 'employee', targetUserId: 'lead' };
  const result = { offboardedUserId: 'employee', handoverFolderId: 'handover' };
  vi.mocked(apiClient.post).mockResolvedValue({ value: result });
  expect(await departmentApi.offboardEmployee('department', payload as any, 'same-operation')).toEqual(result);
  expect(apiClient.post).toHaveBeenCalledWith('/department/department/employees/offboard', payload,
    { headers: { 'Idempotency-Key': 'same-operation' } });
});

it('does not turn an HTTP failure into a success result', async () => {
  vi.mocked(apiClient.post).mockRejectedValue(new Error('Security synchronization pending'));
  await expect(departmentApi.offboardEmployee('department', { employeeId: 'employee' } as any, 'same-operation'))
    .rejects.toThrow('Security synchronization pending');
});
