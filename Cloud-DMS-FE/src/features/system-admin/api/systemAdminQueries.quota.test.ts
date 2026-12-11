import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { getStorageProvidersApi, getSystemTenantsApi, getSystemTenantsListApi } from './systemAdminQueries';
const get = vi.hoisted(() => vi.fn());
vi.mock('@/api/axiosClient', () => ({ default: { get } }));

describe('quota refresh query errors', () => {
  beforeEach(() => { vi.resetAllMocks(); vi.spyOn(console, 'error').mockImplementation(() => {}); });
  afterEach(() => vi.restoreAllMocks());
  it('propagates tenant failures for strict refreshes and keeps the legacy fallback', async () => {
    get.mockRejectedValue(new Error('offline'));
    await expect(getSystemTenantsApi(undefined, true)).rejects.toThrow('offline');
    await expect(getSystemTenantsListApi(undefined, true)).rejects.toThrow('offline');
    await expect(getSystemTenantsApi()).resolves.toMatchObject({ items: [] });
  });
  it('propagates provider failures for strict refreshes and keeps the legacy fallback', async () => {
    get.mockRejectedValue(new Error('offline'));
    await expect(getStorageProvidersApi(true)).rejects.toThrow('offline');
    await expect(getStorageProvidersApi()).resolves.toEqual([]);
  });
  it('rejects malformed payloads rather than presenting a refreshed empty list', async () => {
    get.mockResolvedValue({ unexpected: true });
    await expect(getStorageProvidersApi(true)).rejects.toThrow('không hợp lệ');
    await expect(getSystemTenantsApi(undefined, true)).rejects.toThrow('không hợp lệ');
  });
  it('accepts valid empty lists during a strict refresh', async () => {
    get.mockResolvedValue({ data: [] });
    await expect(getStorageProvidersApi(true)).resolves.toEqual([]);
    await expect(getSystemTenantsApi(undefined, true)).resolves.toMatchObject({ items: [] });
  });
});
