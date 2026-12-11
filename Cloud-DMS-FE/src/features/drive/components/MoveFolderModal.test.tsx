import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { MoveFolderModal } from './MoveFolderModal';
import { folderApi } from '../api/folderApi';

vi.mock('../api/folderApi', () => ({ folderApi: { getRoot: vi.fn(), getChildren: vi.fn() } }));

it('waits for physical move confirmation and prevents duplicate submissions or closing', async () => {
  vi.mocked(folderApi.getRoot).mockResolvedValue({ folders: [], files: [], breadcrumb: [] });
  let finish!: () => void;
  const move = vi.fn(() => new Promise<void>(resolve => { finish = resolve; }));
  const close = vi.fn();
  render(<MoveFolderModal isOpen item={{ id: 'folder', name: 'Work', type: 'folder' }} driveKind="Personal"
    driveOwnerId="owner" onClose={close} onMove={move} />);
  await screen.findByText('Không có thư mục con nào');
  fireEvent.click(screen.getByRole('button', { name: 'Di chuyển đến đây' }));
  expect(move).toHaveBeenCalledWith(null);
  const submit = screen.getByRole('button', { name: 'Đang di chuyển…' });
  expect(submit).toBeDisabled();
  expect(screen.getByRole('status')).toHaveTextContent('Đang di chuyển dữ liệu');
  fireEvent.click(submit); fireEvent.click(screen.getByRole('button', { name: 'Hủy bỏ' }));
  expect(move).toHaveBeenCalledOnce(); expect(close).not.toHaveBeenCalled();
  finish();
  await waitFor(() => expect(screen.getByRole('button', { name: 'Di chuyển đến đây' })).toBeEnabled());
});
