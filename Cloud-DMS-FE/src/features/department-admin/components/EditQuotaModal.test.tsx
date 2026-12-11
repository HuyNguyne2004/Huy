import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { EditQuotaModal } from './EditQuotaModal';
import type { DepartmentMember } from '../types';

const baseMember: DepartmentMember = {
  id: 'user-1',
  name: 'Nguyen Van A',
  email: 'a@test.example',
  role: 'Nhân viên',
  subTeam: 'IT',
  allocatedQuotaGB: 5,
  usedSpaceGB: 3,
  fileCount: 10,
  lastActive: 'Đang hoạt động',
  status: 'active',
  avatarInitials: 'NA',
  avatarColor: 'bg-blue-600',
};

function submitForm() {
  // form is the only form in the modal
  const form = document.querySelector('form') as HTMLFormElement;
  fireEvent.submit(form);
}

function setQuotaInput(value: number) {
  const input = screen.getByRole('spinbutton') as HTMLInputElement;
  fireEvent.change(input, { target: { value: String(value) } });
}

describe('EditQuotaModal', () => {
  it('shows exact server error message when onSave throws Error', async () => {
    // member usedSpaceGB=1, allocatedQuotaGB=5; quota 4 is valid (above used), onSave rejects
    const member = { ...baseMember, usedSpaceGB: 1 };
    const serverMsg = 'Không thể giảm hạn mức xuống mức này ... Mức thấp nhất có thể đặt là 1,3 GB.';
    const onSave = vi.fn().mockRejectedValue(new Error(serverMsg));

    render(
      <EditQuotaModal
        isOpen
        member={member}
        departmentName="IT"
        deptAvailableGB={10}
        onClose={vi.fn()}
        onSave={onSave}
      />
    );

    setQuotaInput(4);
    submitForm();

    expect(await screen.findByText(serverMsg)).toBeInTheDocument();
    // must NOT show the generic fallback
    expect(screen.queryByText('Không thể cập nhật hạn mức. Vui lòng kiểm tra lại.')).not.toBeInTheDocument();
  });

  it('shows free-space button when new quota < used, calls onRequestFreeSpace, then shows confirmation', async () => {
    // usedSpaceGB=3; quota 2 < used → isLowerThanUsed; submit hits early return with error
    const onSave = vi.fn();
    const onRequestFreeSpace = vi.fn().mockResolvedValue(undefined);

    render(
      <EditQuotaModal
        isOpen
        member={baseMember}
        departmentName="IT"
        deptAvailableGB={10}
        onClose={vi.fn()}
        onSave={onSave}
        onRequestFreeSpace={onRequestFreeSpace}
      />
    );

    setQuotaInput(2); // 2 GB < usedSpaceGB 3 GB → isLowerThanUsed
    submitForm();

    const btn = await screen.findByRole('button', { name: /Yêu cầu giải phóng dung lượng/ });
    expect(btn).toBeInTheDocument();

    fireEvent.click(btn);

    expect(await screen.findByText(/Đã gửi yêu cầu giải phóng dung lượng tới Nguyen Van A/)).toBeInTheDocument();
    expect(onRequestFreeSpace).toHaveBeenCalledOnce();
    expect(onRequestFreeSpace).toHaveBeenCalledWith('user-1');

    // button disabled after success
    await waitFor(() => expect(btn).toBeDisabled());
    expect(onSave).not.toHaveBeenCalled();
  });

  it('does not show free-space button when new quota >= used', async () => {
    // usedSpaceGB=1; quota 2 >= used → isLowerThanUsed=false; server error shown but no button
    const member = { ...baseMember, usedSpaceGB: 1 };
    const onSave = vi.fn().mockRejectedValue(new Error('some server error'));
    const onRequestFreeSpace = vi.fn();

    render(
      <EditQuotaModal
        isOpen
        member={member}
        departmentName="IT"
        deptAvailableGB={10}
        onClose={vi.fn()}
        onSave={onSave}
        onRequestFreeSpace={onRequestFreeSpace}
      />
    );

    setQuotaInput(2); // 2 GB >= usedSpaceGB 1 GB → isLowerThanUsed=false
    submitForm();

    await screen.findByText('some server error');
    expect(screen.queryByRole('button', { name: /Yêu cầu giải phóng dung lượng/ })).not.toBeInTheDocument();
  });
});
