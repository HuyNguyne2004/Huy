import React from 'react';
import { act, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { SystemAdminPortal } from './SystemAdminPortal';

const state = vi.hoisted(() => ({
  page: vi.fn(), list: vi.fn(), providers: vi.fn(), activities: vi.fn(), logs: vi.fn(), toast: vi.fn(),
  refresh: undefined as undefined | (() => Promise<void>),
}));
vi.mock('@/context/AppContext', () => ({ useAppContext: () => ({ activeNav: 'tenants', searchQuery: 'company', addToast: state.toast, setActiveNav: vi.fn() }) }));
vi.mock('./api/systemAdminQueries', () => ({ getSystemTenantsApi: state.page, getSystemTenantsListApi: state.list,
  getStorageProvidersApi: state.providers, getSystemActivitiesApi: state.activities, getAuditLogsApi: state.logs }));
vi.mock('./api/systemAdminCommands', () => ({}));
vi.mock('@/features/tenants/TenantPortal', () => ({ TenantPortal: () => null }));
vi.mock('./components', () => ({ CreateTenantModal: () => null, TenantDetailsModal: (props: { onQuotaUpdated: () => Promise<void> }) => { state.refresh = props.onQuotaUpdated; return null; } }));
vi.mock('./views', () => ({ DashboardView: () => null, AdminHubView: () => null, StorageProvidersView: () => null,
  AuditLogsView: () => null, QuotaRequestsView: () => null,
  TenantManagementView: ({ tenants }: { tenants: { id: string }[] }) => <div>{tenants.map(t => t.id).join(',')}</div> }));

describe('system quota refresh', () => {
  beforeEach(() => {
    vi.resetAllMocks(); state.refresh = undefined;
    state.page.mockResolvedValue({ items: [{ id: 'before' }], pageNumber: 1, totalPages: 1, totalCount: 1 });
    state.list.mockResolvedValue([{ id: 'unfiltered-dashboard-result' }]);
    state.providers.mockResolvedValue([]); state.activities.mockResolvedValue([]); state.logs.mockResolvedValue([]);
  });

  it('refreshes the provider pool and filtered tenant page after saving', async () => {
    render(<SystemAdminPortal />); await screen.findByText('before');
    state.page.mockResolvedValue({ items: [{ id: 'after' }], pageNumber: 1, totalPages: 1, totalCount: 1 });
    await act(async () => { await state.refresh!(); });
    expect(screen.getByText('after')).toBeInTheDocument();
    expect(screen.queryByText('unfiltered-dashboard-result')).not.toBeInTheDocument();
    expect(state.page).toHaveBeenLastCalledWith({ pageNumber: 1, pageSize: 10, searchTerm: 'company' }, true);
    expect(state.providers).toHaveBeenCalled(); expect(state.toast).toHaveBeenCalledWith('success', expect.any(String));
  });

  it('propagates a page-refresh failure to the editor instead of claiming full refresh success', async () => {
    const logging = vi.spyOn(console, 'error').mockImplementation(() => {});
    try {
      render(<SystemAdminPortal />); await waitFor(() => expect(state.page).toHaveBeenCalledTimes(1));
      state.page.mockRejectedValue(new Error('offline'));
      await act(async () => { await expect(state.refresh!()).rejects.toThrow('Không thể làm mới'); });
      expect(state.toast).not.toHaveBeenCalled();
    } finally { logging.mockRestore(); }
  });
});
