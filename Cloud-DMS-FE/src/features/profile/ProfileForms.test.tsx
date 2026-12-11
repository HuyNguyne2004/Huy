import React from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { OwnProfileForm } from './OwnProfileForm';
import { OrganizationInformationForm } from './OrganizationInformationForm';

const api = vi.hoisted(() => ({ getMe: vi.fn(), saveProfile: vi.fn(), getOrg: vi.fn(), saveOrg: vi.fn(), updateUser: vi.fn(), password: vi.fn(), logout: vi.fn() }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => ({ updateUser: api.updateUser, logout: api.logout }) }));
vi.mock('@/features/auth/api/authApi', () => ({ getMeApi: api.getMe }));
vi.mock('./profileApi', () => ({ changeOwnPassword: api.password, saveOwnProfile: api.saveProfile, getOrganizationInformation: api.getOrg, saveOrganizationInformation: api.saveOrg }));
const me = { userId: 'me', email: 'me@example.test', firstName: 'First', lastName: 'Last',
  role: 'Employee', roles: ['Employee'], tenantId: 'tenant', departmentId: 'dept', permissions: [],
  phoneNumber: null, jobTitle: 'Engineer', location: null, timezone: null };

beforeEach(() => { vi.resetAllMocks(); api.getMe.mockResolvedValue(me); api.saveProfile.mockResolvedValue(undefined);
  api.getOrg.mockResolvedValue({ id: 'org', code: 'FIXED', name: 'Original', description: 'Old' });
  api.saveOrg.mockResolvedValue({ id: 'org', code: 'FIXED', name: 'Changed', description: null }); });

describe('own profile form', () => {
  it.each(['SystemAdmin', 'TenantAdmin', 'DepartmentAdmin', 'Employee'])('simplifies %s profile without clearing hidden values', async role => {
    api.getMe.mockResolvedValue({ ...me, role, roles: [role], timezone: 'Asia/Ho_Chi_Minh' });
    render(<OwnProfileForm />);
    await screen.findByLabelText('Địa chỉ');
    expect(screen.getByLabelText('Họ')).toHaveValue('First');
    expect(screen.getByLabelText('Tên đệm và tên')).toHaveValue('Last');
    expect(screen.getByRole('heading', { name: 'Đổi mật khẩu' })).toBeInTheDocument();
    expect(screen.queryByLabelText('Chức danh')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Múi giờ')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Địa điểm')).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Địa chỉ'), { target: { value: 'New address' } });
    fireEvent.click(screen.getByRole('button', { name: 'Lưu hồ sơ' }));
    await waitFor(() => expect(api.saveProfile).toHaveBeenCalledWith(expect.objectContaining({
      location: 'New address', jobTitle: 'Engineer', timezone: 'Asia/Ho_Chi_Minh',
    })));
  });
  it('preserves explicit name fields, saves optional fields and refreshes the shell user', async () => {
    const saved = { ...me, firstName: 'New', phoneNumber: '+84 123', location: 'Hanoi' };
    api.getMe.mockResolvedValueOnce(me).mockResolvedValueOnce(saved);
    const onSaved = vi.fn(); render(<OwnProfileForm onSaved={onSaved} />);
    fireEvent.change(await screen.findByLabelText('Họ'), { target: { value: 'New' } });
    fireEvent.change(screen.getByLabelText('Số điện thoại'), { target: { value: '+84 123' } });
    fireEvent.change(screen.getByLabelText('Địa chỉ'), { target: { value: 'Hanoi' } });
    expect(screen.getByLabelText('Email')).toHaveAttribute('readonly');
    fireEvent.click(screen.getByRole('button', { name: 'Lưu hồ sơ' }));
    await screen.findByText('Đã lưu hồ sơ cá nhân.');
    expect(api.saveProfile).toHaveBeenCalledWith({ firstName: 'New', lastName: 'Last', phoneNumber: '+84 123', jobTitle: 'Engineer', location: 'Hanoi', timezone: null });
    expect(api.updateUser).toHaveBeenCalledWith(expect.objectContaining({ id: 'me', fullName: 'New Last' }));
    expect(onSaved).toHaveBeenCalledWith(saved);
  });
  it('keeps entered data and does not report success when saving fails', async () => {
    api.saveProfile.mockRejectedValue(new Error('Validation failed'));
    render(<OwnProfileForm />);
    fireEvent.change(await screen.findByLabelText('Họ'), { target: { value: 'Retry' } });
    fireEvent.click(screen.getByRole('button', { name: 'Lưu hồ sơ' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Validation failed');
    expect(screen.getByLabelText('Họ')).toHaveValue('Retry'); expect(api.updateUser).not.toHaveBeenCalled();
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });
  it('distinguishes a saved profile from a failed refresh', async () => {
    api.getMe.mockResolvedValueOnce(me).mockRejectedValueOnce(new Error('Offline'));
    render(<OwnProfileForm />); await screen.findByLabelText('Họ');
    fireEvent.click(screen.getByRole('button', { name: 'Lưu hồ sơ' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Hồ sơ đã được lưu.');
    expect(screen.getByRole('status')).toHaveTextContent('Đã lưu hồ sơ cá nhân.');
  });
  it('allows retrying a failed initial load', async () => {
    api.getMe.mockRejectedValueOnce(new Error('Offline'));
    render(<OwnProfileForm />);
    fireEvent.click(await screen.findByRole('button', { name: 'Thử lại' }));
    expect(await screen.findByLabelText('Họ')).toHaveValue('First');
  });
});

describe('organization information form', () => {
  it.each(['tenant', 'department'] as const)('saves %s name and allows clearing description', async kind => {
    const refresh = vi.fn().mockResolvedValue(undefined);
    render(<OrganizationInformationForm kind={kind} onSaved={refresh} />);
    fireEvent.change(await screen.findByLabelText('Tên'), { target: { value: 'Changed' } });
    fireEvent.change(screen.getByLabelText('Mô tả'), { target: { value: '' } });
    expect(screen.getByLabelText('Mã định danh')).toHaveAttribute('readonly');
    fireEvent.click(screen.getByRole('button', { name: 'Lưu thông tin' }));
    await screen.findByText('Đã lưu thông tin.');
    expect(api.getOrg).toHaveBeenCalledWith(kind);
    expect(api.saveOrg).toHaveBeenCalledWith(kind, expect.objectContaining({ name: 'Changed', description: null }));
    await waitFor(() => expect(refresh).toHaveBeenCalledTimes(1));
  });
  it('does not refresh or show success after a failed update', async () => {
    api.saveOrg.mockRejectedValue(new Error('Forbidden')); const refresh = vi.fn();
    render(<OrganizationInformationForm kind="department" onSaved={refresh} />);
    await screen.findByLabelText('Tên'); fireEvent.click(screen.getByRole('button', { name: 'Lưu thông tin' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Forbidden');
    expect(refresh).not.toHaveBeenCalled(); expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });
});
