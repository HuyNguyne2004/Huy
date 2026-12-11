import React from 'react';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import apiClient from '@/api/axiosClient';
import { driveApi, mapSharedByMeFileItemDto } from '../api/driveApi';
import { SharedByMeView } from './SharedByMeView';

const auth = vi.hoisted(() => ({ role: 'Employee' }));
vi.mock('@/context/AuthContext', () => ({ useAuth: () => ({ user: auth }) }));
vi.mock('@/features/document-submission', () => ({ DocumentDetailsModal: () => null }));
vi.mock('@/api/axiosClient', async original => ({ ...await original<typeof import('@/api/axiosClient')>(),
  default: { get: vi.fn(), post: vi.fn(), delete: vi.fn() } }));

const recipient = { recipientId: 'reader', name: 'Reader', email: 'reader@example.test', role: 'Viewer', principalKind: 'User', sharedAt: '2026-11-29T00:00:00Z' };
const folder = { id: 'folder', name: 'Shared Work', resourceType: 'folder', recipients: [recipient], totalRecipients: 1 };
const zip = { id: 'zip', name: 'Package.zip', resourceType: 'file', archiveKind: 'folder', recipients: [recipient], totalRecipients: 1 };

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(apiClient.get).mockImplementation(async (url) => url === '/files/shared-by-me'
    ? { value: { items: [folder, zip], totalCount: 2, pageNumber: 1, pageSize: 15 } } as any
    : { value: [] } as any);
  vi.mocked(apiClient.delete).mockResolvedValue({});
  vi.mocked(apiClient.post).mockResolvedValue({});
});

it.each(['Employee', 'DepartmentAdmin'])('lists outgoing folders and opens folder management for %s', async role => {
  auth.role = role;
  render(<SharedByMeView />);
  const name = await screen.findByText('Shared Work');
  const row = name.closest('tr')!;
  expect(within(row).getByTitle('Tải xuống tệp')).toBeDisabled();
  expect(within(row).getByTitle('Xem chi tiết tài liệu')).toBeDisabled();
  fireEvent.click(within(row).getByRole('button', { name: 'Quản lý' }));
  await waitFor(() => expect(apiClient.get).toHaveBeenCalledWith('/folders/folder/shares'));
  expect(apiClient.get).not.toHaveBeenCalledWith('/files/folder/shares');
});

it('routes folder and ZIP package revocation to different resource APIs', async () => {
  render(<SharedByMeView />);
  const folderRow = (await screen.findByText('Shared Work')).closest('tr')!;
  fireEvent.click(within(folderRow).getByTitle('Thu hồi quyền của Reader'));
  await waitFor(() => expect(apiClient.delete).toHaveBeenCalledWith('/folders/folder/share/reader', expect.anything()));
  const fileRow = screen.getByText('Package.zip').closest('tr')!;
  fireEvent.click(within(fileRow).getByTitle('Thu hồi quyền của Reader'));
  await waitFor(() => expect(apiClient.delete).toHaveBeenCalledWith('/files/zip/share/reader'));
});

it('keeps a ZIP folder package a file and distinguishes team principals', () => {
  expect(mapSharedByMeFileItemDto(zip)).toMatchObject({ type: 'file', archiveKind: 'folder' });
  expect(mapSharedByMeFileItemDto(folder)).toMatchObject({ type: 'folder', fileType: 'folder' });
  expect(mapSharedByMeFileItemDto({ ...folder, recipients: [{ ...recipient, principalKind: 'Team' }] }).recipients[0].principalKind).toBe('Team');
});

it.each([['file', 1], ['folder', 3]] as const)('revokes a %s team grant with the principal kind preserved', async (type, kind) => {
  await driveApi.revokeOutgoingShare({ id: 'resource', type }, { ...recipient, principalKind: 'Team' });
  expect(apiClient.post).toHaveBeenCalledWith('/file-access/mutations', expect.objectContaining({
    kind, resourceId: 'resource', principalId: 'reader', principalKind: 1,
  }), expect.anything());
  expect(apiClient.delete).not.toHaveBeenCalled();
});
