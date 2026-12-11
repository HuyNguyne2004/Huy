import React from 'react';
import { beforeEach, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import { AuditLogsView } from '@/features/system-admin/views/AuditLogsView';
import { TenantActivityView } from '@/features/tenants/views/TenantActivityView';
import { DepartmentLogsView } from '@/features/department-admin/views/DepartmentLogsView';
import { AuditLogEntry } from '@/features/system-admin/types';
import { DepartmentInfo } from '@/features/department-admin/types';

const api = vi.hoisted(() => ({ tenant: vi.fn(), department: vi.fn() }));
vi.mock('@/features/tenants/context/TenantAdminContext', () => ({ useTenantAdminContext: () => ({ tenant: { id: 'tenant' }, departments: [] }) }));
vi.mock('@/features/tenants/api', () => ({ getTenantAuditLogs: api.tenant }));
vi.mock('@/features/department-admin/api/departmentApi', () => ({ departmentApi: { getDepartmentLogs: api.department } }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => ({ user: { departmentId: 'dept' } }) }));
const log = { id: 'log', actor: 'User', action: 'Upload', timestamp: '2026-12-09T00:00:00Z', details: 'Recorded activity', status: 'Success', ipAddress: '192.0.2.10' };
beforeEach(() => vi.resetAllMocks());

function renderRole(role: string, populated: boolean) {
  const logs = populated ? [log] : [];
  const page = { items: logs, totalCount: logs.length, totalPages: 1 };
  api.tenant.mockResolvedValue(page); api.department.mockResolvedValue(page);
  if (role === 'SystemAdmin') return render(<AuditLogsView logs={logs as AuditLogEntry[]} />);
  if (role === 'TenantAdmin') return render(<TenantActivityView onBackToOverview={vi.fn()} />);
  return render(<DepartmentLogsView department={{ id: 'dept', name: 'Dept' } as DepartmentInfo} members={[]} onBackToHub={vi.fn()} />);
}

it.each([['SystemAdmin', 6], ['TenantAdmin', 7], ['DepartmentAdmin', 6]] as const)('%s audit rows omit IP and align with the remaining headers', async (role, columns) => {
  renderRole(role, true);
  await screen.findByText('Recorded activity');
  const table = screen.getByRole('table');
  expect(within(table).getAllByRole('columnheader')).toHaveLength(columns);
  expect(within(table).queryByRole('columnheader', { name: /IP/ })).not.toBeInTheDocument();
  expect(within(table).queryByText(log.ipAddress)).not.toBeInTheDocument();
  const row = screen.getByText('Recorded activity').closest('tr')!;
  expect(within(row).getAllByRole('cell')).toHaveLength(columns);
});

it.each([['SystemAdmin', 6], ['TenantAdmin', 7], ['DepartmentAdmin', 6]] as const)('%s audit empty state spans the remaining columns', async (role, columns) => {
  renderRole(role, false);
  await screen.findByText(/Không (tìm thấy|có).*(nhật ký|bản ghi)/);
  expect(screen.getByRole('table').querySelector('tbody td[colspan]')).toHaveAttribute('colspan', String(columns));
});
