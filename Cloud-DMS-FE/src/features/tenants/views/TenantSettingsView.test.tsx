import React from 'react';
import { beforeEach, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { TenantSettingsView } from './TenantSettingsView';

const api = vi.hoisted(() => ({ get: vi.fn(), put: vi.fn() }));
vi.mock('@/api/axiosClient', () => ({ default: api }));
vi.mock('@/features/profile/OwnProfileForm', () => ({ OwnProfileForm: () => <div>Personal profile</div> }));
vi.mock('@/features/profile/OrganizationInformationForm', () => ({ OrganizationInformationForm: () => <div>Company information editor</div> }));
beforeEach(() => vi.resetAllMocks());

it('keeps profile editing and navigation without a virus-policy control or policy API requests', () => {
  const onBack = vi.fn();
  render(<TenantSettingsView onBackToOverview={onBack} />);
  expect(screen.getByText('Personal profile')).toBeInTheDocument();
  expect(screen.queryByText('Company information editor')).not.toBeInTheDocument();
  expect(screen.queryByRole('switch')).not.toBeInTheDocument();
  expect(screen.queryByText(/quét virus/i)).not.toBeInTheDocument();
  expect(api.get).not.toHaveBeenCalled(); expect(api.put).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button', { name: 'Quay lại' }));
  expect(onBack).toHaveBeenCalledOnce();
});
