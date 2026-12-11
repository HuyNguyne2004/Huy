import React from 'react';
import { expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { TenantQuotaView } from './TenantQuotaView';
import { TenantInfo } from '../types';
vi.mock('@/context/AppContext', () => ({ useAppContext: () => ({ addToast: vi.fn() }) }));
vi.mock('@/features/tenants/context/TenantAdminContext', () => ({ useTenantAdminContext: () => ({ refreshTenantData: vi.fn(), departments: [] }) }));
vi.mock('@/features/quota', () => ({ PendingQuotaTable: () => null, MyQuotaRequestsPanel: () => null, RequestQuotaModal: () => null }));
vi.mock('../components', () => ({ DepartmentQuotaHistoryTable: () => null, DepartmentExpiringFilesTable: () => null }));
it('keeps tenant quota management without displaying the plan badge', () => {
  render(<TenantQuotaView tenant={{ id: 'tenant', name: 'Tenant', plan: 'STARTER', storageQuotaBytes: 1024 ** 3 } as TenantInfo} onBackToOverview={vi.fn()} />);
  expect(screen.getByText('Tổng hạn mức Doanh nghiệp')).toBeInTheDocument();
  expect(screen.queryByText(/Gói STARTER/)).not.toBeInTheDocument();
});
