import React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { ChangePasswordForm } from './ChangePasswordForm';
const api = vi.hoisted(() => ({ change: vi.fn(), logout: vi.fn() }));
vi.mock('./profileApi', () => ({ changeOwnPassword: api.change }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => ({ logout: api.logout }) }));
beforeEach(() => { vi.resetAllMocks(); api.change.mockResolvedValue(undefined); api.logout.mockResolvedValue(undefined); });
function fill(next = 'NewPassword123!', confirmation = next) {
  fireEvent.change(screen.getByLabelText('Mật khẩu hiện tại'), { target: { value: 'OldPassword123!' } });
  fireEvent.change(screen.getByLabelText('Mật khẩu mới'), { target: { value: next } });
  fireEvent.change(screen.getByLabelText('Xác nhận mật khẩu mới'), { target: { value: confirmation } });
}
function submit() { fireEvent.submit(screen.getByLabelText('Mật khẩu hiện tại').closest('form')!); }

it('uses the real change command, clears secrets and signs out only after success', async () => {
  render(<ChangePasswordForm />); fill(); submit();
  await waitFor(() => expect(api.logout).toHaveBeenCalledOnce());
  expect(api.change).toHaveBeenCalledWith({ currentPassword: 'OldPassword123!', newPassword: 'NewPassword123!' });
  expect(screen.getByLabelText('Mật khẩu hiện tại')).toHaveValue('');
  expect(screen.getByLabelText('Mật khẩu mới')).toHaveValue('');
  expect(screen.getByLabelText('Xác nhận mật khẩu mới')).toHaveValue('');
  expect(screen.getByRole('status')).toHaveTextContent('Đổi mật khẩu thành công');
  expect(screen.getByRole('button', { name: 'Đổi mật khẩu' })).toBeDisabled();
});

it('rejects missing values and mismatched confirmation without sending a request', () => {
  render(<ChangePasswordForm />); submit(); expect(screen.getByRole('alert')).toHaveTextContent('nhập đầy đủ');
  fill('NewPassword123!', 'DifferentPassword!'); submit();
  expect(screen.getByRole('alert')).toHaveTextContent('không khớp');
  expect(api.change).not.toHaveBeenCalled(); expect(api.logout).not.toHaveBeenCalled();
});

it.each(['short', 'é'.repeat(37)])('enforces the backend UTF-8 byte limits', value => {
  render(<ChangePasswordForm />); fill(value); submit();
  expect(screen.getByRole('alert')).toHaveTextContent('12 đến 72 byte UTF-8');
  expect(api.change).not.toHaveBeenCalled();
});

it('accepts a Unicode password at the actual 12-byte lower bound', async () => {
  render(<ChangePasswordForm />); fill('é'.repeat(6)); submit();
  await waitFor(() => expect(api.change).toHaveBeenCalledWith(expect.objectContaining({ newPassword: 'é'.repeat(6) })));
});

it.each([
  ['password_mismatch', 'Mật khẩu hiện tại không đúng'],
  ['identity_no_password', 'Tài khoản này chưa có mật khẩu'],
  ['password_policy', '12 đến 72 byte'],
  ['authentication_failed', 'bị giới hạn'],
])('shows the server error %s without claiming success or logging out', async (code, expected) => {
  api.change.mockRejectedValueOnce(new Error(code)); render(<ChangePasswordForm />); fill(); submit();
  expect(await screen.findByRole('alert')).toHaveTextContent(expected);
  expect(api.logout).not.toHaveBeenCalled(); expect(screen.queryByRole('status')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Đổi mật khẩu' })).not.toBeDisabled();
});

it('does not expose internal failure text', async () => {
  api.change.mockRejectedValueOnce(new Error('internal-secret-error')); render(<ChangePasswordForm />); fill(); submit();
  expect(await screen.findByRole('alert')).toHaveTextContent('Không thể đổi mật khẩu lúc này');
  expect(screen.queryByText('internal-secret-error')).not.toBeInTheDocument();
});

it('blocks duplicate pending submissions and waits for the response before logout', async () => {
  let resolve!: () => void;
  api.change.mockReturnValueOnce(new Promise<void>(r => { resolve = r; }));
  render(<ChangePasswordForm />); fill(); submit(); submit();
  expect(api.change).toHaveBeenCalledOnce(); expect(api.logout).not.toHaveBeenCalled();
  await act(async () => resolve()); await waitFor(() => expect(api.logout).toHaveBeenCalledOnce());
});

it('distinguishes successful password change from a failed local sign-out', async () => {
  api.logout.mockRejectedValueOnce(new Error('offline')); render(<ChangePasswordForm />); fill(); submit();
  expect(await screen.findByRole('alert')).toHaveTextContent('Mật khẩu đã đổi thành công');
  expect(screen.getByRole('status')).toHaveTextContent('Đổi mật khẩu thành công');
  expect(api.change).toHaveBeenCalledOnce();
});

it('can reveal and hide a password without submitting', () => {
  render(<ChangePasswordForm />); fill();
  const input = screen.getByLabelText('Mật khẩu hiện tại'); expect(input).toHaveAttribute('type', 'password');
  fireEvent.click(screen.getByRole('button', { name: 'Hiện mật khẩu hiện tại' }));
  expect(input).toHaveAttribute('type', 'text');
  fireEvent.click(screen.getByRole('button', { name: 'Ẩn mật khẩu hiện tại' }));
  expect(input).toHaveAttribute('type', 'password'); expect(api.change).not.toHaveBeenCalled();
});
