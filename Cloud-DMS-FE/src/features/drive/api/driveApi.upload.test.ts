import { beforeEach, expect, it, vi } from 'vitest';
import { driveApi } from './driveApi';

const api = vi.hoisted(() => ({ post: vi.fn() }));
vi.mock('@/api/axiosClient', () => ({ default: api, BASE_URL: '/api' }));

beforeEach(() => { vi.resetAllMocks(); api.post.mockResolvedValue({ value: { id: 'package' } }); });

it('sends the complete folder and its original paths in one multipart package request', async () => {
  const files = ['Tài liệu/a.txt', 'Tài liệu/Con/b.txt'].map(path => {
    const file = new File(['hello'], path.split('/').at(-1)!, { type: 'text/plain' });
    Object.defineProperty(file, 'webkitRelativePath', { value: path });
    return file;
  });
  const progress = vi.fn();
  await driveApi.uploadFiles(files, 'parent', ['Tài liệu', 'Tài liệu/Trống'], progress,
    undefined, 'personal', 'dept', 60);

  expect(api.post).toHaveBeenCalledOnce();
  const [url, body, config] = api.post.mock.calls[0];
  expect(url).toBe('/files/packages');
  expect(body.getAll('files')).toHaveLength(2);
  expect(body.getAll('relativePaths')).toEqual(['Tài liệu/a.txt', 'Tài liệu/Con/b.txt']);
  expect(body.getAll('directories')).toEqual(['Tài liệu', 'Tài liệu/Trống']);
  expect(body.get('name')).toBe('Tài liệu.zip');
  expect(body.get('folderId')).toBe('parent');
  expect(body.get('drive')).toBe('personal');
  expect(body.get('departmentId')).toBe('dept');
  expect(body.get('retentionDays')).toBe('60');
  expect(body.get('transparent')).toBe('true');
  expect(body.get('compression')).toBe('fastest');
  expect(body.has('replaceFileId')).toBe(false);
  expect(config.onUploadProgress).toBe(progress);
});
