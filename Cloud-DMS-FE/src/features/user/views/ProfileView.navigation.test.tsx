import React, { useState } from 'react';
import { beforeEach, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { ProfileView } from './ProfileView';
import { Sidebar } from '@/layouts/Sidebar';
import { UserProfile } from '../types';

const auth = vi.hoisted(() => ({ role: 'Employee' }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => ({ user: { id: 'employee', role: auth.role, fullName: 'Employee', departmentId: 'dept' }, logout: vi.fn() }) }));
vi.mock('@/features/profile/OwnProfileForm', () => ({ OwnProfileForm: () => <div>Personal profile form</div> }));
beforeEach(() => { auth.role = 'Employee'; });
const user = { id: 'employee', fullName: 'Employee User', email: 'employee@example.test', department: 'Dept',
  role: 'Employee', storageUsedGB: 1, storageQuotaGB: 5, twoFactorEnabled: false } as UserProfile;

it.each(['Employee', 'User'])('%s sidebar opens settings without a separate activity entry', role => {
  auth.role = role;
  const navigate = vi.fn();
  render(<Sidebar activeNav="settings" onSelectNav={navigate} />);
  expect(screen.queryByRole('button', { name: 'Nhật ký hoạt động' })).not.toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'Hồ sơ & Cài đặt' }));
  expect(navigate).toHaveBeenCalledWith('settings');
});

it('switches between profile and activity inside settings without restoring storage/security tabs', () => {
  function Settings() {
    const [tab, setTab] = useState<'info' | 'activity'>('info');
    return <ProfileView currentUser={user} onUpdateProfile={vi.fn()} activities={[]} onShowToast={vi.fn()}
      onGoToDrive={vi.fn()} initialTab={tab} onTabChange={setTab} />;
  }
  render(<Settings />);
  expect(screen.getByText('Personal profile form')).toBeInTheDocument();
  expect(screen.getAllByRole('tab')).toHaveLength(2);
  fireEvent.click(screen.getByRole('tab', { name: 'Nhật ký hoạt động' }));
  expect(screen.getByText('Nhật ký hoạt động tài khoản')).toBeInTheDocument();
  expect(screen.queryByText('Personal profile form')).not.toBeInTheDocument();
  expect(screen.getByRole('tab', { name: 'Nhật ký hoạt động' })).toHaveAttribute('aria-selected', 'true');
  fireEvent.click(screen.getByRole('tab', { name: 'Hồ sơ cá nhân' }));
  expect(screen.getByText('Personal profile form')).toBeInTheDocument();
  expect(screen.queryByText('Nhật ký hoạt động tài khoản')).not.toBeInTheDocument();
});
