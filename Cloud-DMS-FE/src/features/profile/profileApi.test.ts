import { expect, it, vi } from 'vitest';
const put = vi.hoisted(() => vi.fn().mockResolvedValue({}));
const post = vi.hoisted(() => vi.fn().mockResolvedValue(undefined));
vi.mock('@/api/axiosClient', () => ({ default: { put, post } }));
import { changeOwnPassword, saveOrganizationInformation } from './profileApi';
it('only sends the organization display-field allowlist', async () => {
  await saveOrganizationInformation('tenant', { name: 'Name', description: null, id: 'another-tenant', code: 'CHANGED', storageQuotaBytes: 999 } as any);
  expect(put).toHaveBeenCalledWith('/tenant/information', { name: 'Name', description: null });
});
it('changes only the authenticated user password and never sends a target ID or confirmation', async () => {
  await changeOwnPassword({ currentPassword: '  CurrentPassword  ', newPassword: '  NewPassword123!  ', userId: 'someone-else', confirmation: 'unused' } as any);
  expect(post).toHaveBeenCalledWith('/me/password', { currentPassword: '  CurrentPassword  ', newPassword: '  NewPassword123!  ' });
});
