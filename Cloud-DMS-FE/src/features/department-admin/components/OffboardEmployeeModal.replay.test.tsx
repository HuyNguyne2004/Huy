import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { OffboardEmployeeModal } from './OffboardEmployeeModal';
import { departmentApi } from '../api';

vi.mock('../api', () => ({ departmentApi: { offboardEmployee: vi.fn() } }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => ({ user: { id: 'lead' } }) }));
beforeEach(() => { vi.resetAllMocks(); vi.spyOn(console, 'error').mockImplementation(() => {}); });

function open() {
  const employee = { id: 'employee', name: 'Employee', allocatedQuotaGB: 10, usedSpaceGB: 2,
    status: 'active', email: 'employee@example.test' } as any;
  const onSuccess = vi.fn();
  render(<OffboardEmployeeModal isOpen onClose={vi.fn()} employee={employee}
    department={{ id: 'department', name: 'Department', adminId: 'lead' } as any}
    departmentMembers={[employee, { ...employee, id: 'peer', name: 'Peer' }]}
    custodianUserId="lead" onSuccess={onSuccess} />);
  fireEvent.change(screen.getByRole('combobox'), { target: { value: 'peer' } });
  return { form: screen.getByRole('button', { name: /Xác nhận Vô hiệu hóa/ }).closest('form')!, onSuccess };
}

const success = { returnedQuotaBytes: 0, retainedQuotaBytes: 0, reclaimedQuotaBytes: 0,
  offboardedAt: '2026-12-10T12:13:31Z', transferredFilesCount: 1, transferredFoldersCount: 0,
  transferredBytes: 123, abortedUploadSessionsCount: 0, handoverFolderName: 'Handover' } as any;

it('blocks repeated form submissions synchronously while one request is pending', async () => {
  let complete!: (value: any) => void;
  vi.mocked(departmentApi.offboardEmployee).mockImplementation(() => new Promise(resolve => { complete = resolve; }));
  const { form, onSuccess } = open();
  fireEvent.submit(form); fireEvent.submit(form);
  expect(departmentApi.offboardEmployee).toHaveBeenCalledTimes(1);
  expect(vi.mocked(departmentApi.offboardEmployee).mock.calls[0][2]).toEqual(expect.any(String));
  await act(async () => { complete(success); });
  expect(onSuccess).toHaveBeenCalledTimes(1);
});

it('keeps the same key after an ambiguous network failure and accepts the replayed result', async () => {
  vi.mocked(departmentApi.offboardEmployee).mockRejectedValueOnce(new Error('Connection lost')).mockResolvedValueOnce(success);
  const { form, onSuccess } = open();
  fireEvent.submit(form);
  await screen.findByText('Connection lost');
  fireEvent.submit(form);
  await waitFor(() => expect(onSuccess).toHaveBeenCalledTimes(1));
  const calls = vi.mocked(departmentApi.offboardEmployee).mock.calls;
  expect(calls).toHaveLength(2); expect(calls[1][2]).toBe(calls[0][2]);
  expect(calls[1][1]).toEqual(calls[0][1]);
});

it('uses a different key when the user changes the request after a failure', async () => {
  vi.mocked(departmentApi.offboardEmployee).mockRejectedValueOnce(new Error('Connection lost')).mockResolvedValueOnce(success);
  const { form, onSuccess } = open(); fireEvent.submit(form);
  await screen.findByText('Connection lost');
  fireEvent.change(screen.getByPlaceholderText('Nghỉ việc / Chuyển công tác...'), { target: { value: 'Another reason' } });
  fireEvent.submit(form); await waitFor(() => expect(onSuccess).toHaveBeenCalledTimes(1));
  const calls = vi.mocked(departmentApi.offboardEmployee).mock.calls;
  expect(calls[1][2]).not.toBe(calls[0][2]);
});
