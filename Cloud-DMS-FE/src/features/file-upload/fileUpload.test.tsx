import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { act, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import type { DriveItem } from '@/features/drive/types';
import { DriveNewMenu } from './components/DriveNewMenu';
import { useDriveBatchUpload } from './hooks/useDriveBatchUpload';

const mockUploadFiles = vi.fn();
const mockCheckFileConflicts = vi.fn();
const mockRegisterRegularUpload = vi.fn();
const mockEnqueueLarge = vi.fn();

vi.mock('@/features/drive/api/driveApi', () => ({
  driveApi: {
    uploadFiles: (...args: any[]) => mockUploadFiles(...args),
    createFolder: vi.fn().mockResolvedValue({ id: 'folder-1' }),
    checkFileConflicts: (...args: any[]) => mockCheckFileConflicts(...args),
  },
}));

vi.mock('@/services/upload/large/UploadManagerContext', () => ({
  useUploadManager: () => ({
    tasks: [],
    enqueueLarge: (...args: any[]) => mockEnqueueLarge(...args),
    registerRegularUpload: (...args: any[]) => mockRegisterRegularUpload(...args),
    reportPendingCount: vi.fn(),
  }),
}));

describe('DriveNewMenu', () => {
  it('renders all upload actions and triggers callbacks cleanly', () => {
    const onCreateFolder = vi.fn();
    const onOpenSubmission = vi.fn();
    const onSelectFiles = vi.fn();
    const onSelectFolder = vi.fn();

    render(
      <DriveNewMenu
        onCreateFolder={onCreateFolder}
        onOpenSubmission={onOpenSubmission}
        onSelectFiles={onSelectFiles}
        onSelectFolder={onSelectFolder}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /mới/i }));
    expect(screen.getByText('Thư mục mới')).toBeInTheDocument();
    expect(screen.getByText('Nộp tài liệu')).toBeInTheDocument();
    expect(screen.getByText('Tải tệp lên')).toBeInTheDocument();
    expect(screen.getByText('Tải thư mục lên')).toBeInTheDocument();

    fireEvent.click(screen.getByText('Tải tệp lên'));
    expect(onSelectFiles).toHaveBeenCalledTimes(1);
    expect(screen.queryByText('Thư mục mới')).not.toBeInTheDocument();
  });

  it('hides upload actions when showUploadActions is false', () => {
    render(
      <DriveNewMenu
        onCreateFolder={vi.fn()}
        onOpenSubmission={vi.fn()}
        showUploadActions={false}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /mới/i }));
    expect(screen.getByText('Thư mục mới')).toBeInTheDocument();
    expect(screen.queryByText('Tải tệp lên')).not.toBeInTheDocument();
    expect(screen.queryByText('Tải thư mục lên')).not.toBeInTheDocument();
  });
});

describe('useDriveBatchUpload', () => {
  beforeEach(() => {
    vi.resetAllMocks();
    mockCheckFileConflicts.mockResolvedValue([]);
    mockUploadFiles.mockResolvedValue({});
    mockEnqueueLarge.mockResolvedValue(undefined);
    mockRegisterRegularUpload.mockReturnValue({
      id: 'reg-1',
      onProgress: vi.fn(),
      onDone: vi.fn(),
      onError: vi.fn(),
    });
  });

  function fileAt(path: string, content = 'hello') {
    const file = new File([content], path.split('/').at(-1)!, { type: 'text/plain' });
    Object.defineProperty(file, 'webkitRelativePath', { value: path });
    return file;
  }

  function setup(options: Partial<Parameters<typeof useDriveBatchUpload>[0]> = {}) {
    const onNotify = vi.fn();
    const onRefreshAfterSuccess = vi.fn().mockResolvedValue(undefined);
    const onResetInputs = vi.fn();
    const hook = renderHook(() => useDriveBatchUpload({
      existingItems: [], targetFolderId: 'destination', targetLabel: 'Private',
      onNotify, onRefreshAfterSuccess, onResetInputs, ...options,
    }));
    return { ...hook, onNotify, onRefreshAfterSuccess, onResetInputs };
  }

  it.each([
    ['DepartmentAdmin private', 'personal'], ['Employee private', 'personal'], ['DepartmentAdmin Kho chung', 'shared'],
  ] as const)('uploads the whole %s folder once with nested paths and scope intact', async (_, drive) => {
    const files = [fileAt('Tài liệu/a.txt'), fileAt('Tài liệu/Con/a.txt')];
    const directories = ['Tài liệu', 'Tài liệu/Trống'];
    const { result, onNotify, onRefreshAfterSuccess } = setup({ drive, departmentId: 'dept' });
    await act(() => result.current.handleUploadFiles(files, directories));
    expect(result.current.retentionModalProps.fileCount).toBe(2);
    expect(result.current.retentionModalProps.directoryCount).toBe(2);
    act(() => result.current.retentionModalProps.onConfirm(60, false));
    await waitFor(() => expect(onNotify).toHaveBeenCalledWith('success', 'Đã tải lên thành công 2 tệp tin!'));
    expect(mockUploadFiles).toHaveBeenCalledExactlyOnceWith(
      files, 'destination', directories, expect.any(Function), undefined, drive, 'dept', 60,
    );
    expect(mockUploadFiles.mock.calls[0][0].map((file: File) => file.webkitRelativePath))
      .toEqual(['Tài liệu/a.txt', 'Tài liệu/Con/a.txt']);
    expect(mockRegisterRegularUpload).toHaveBeenCalledTimes(2);
    expect(mockEnqueueLarge).not.toHaveBeenCalled();
    expect(onRefreshAfterSuccess).toHaveBeenCalledOnce();
  });

  it('does not mistake folder members for existing top-level files', async () => {
    const { result, onNotify } = setup({ existingItems: [{ id: 'unrelated', name: 'a.txt', type: 'file' } as DriveItem] });
    const files = [fileAt('root/a.txt'), fileAt('root/sub/a.txt')];
    await act(() => result.current.handleUploadFiles(files));
    expect(result.current.conflictModalProps.isOpen).toBe(false);
    expect(result.current.retentionModalProps.replaceCount).toBe(0);
    act(() => result.current.retentionModalProps.onConfirm(30, false));
    await waitFor(() => expect(onNotify).toHaveBeenCalledWith('success', expect.any(String)));
    expect(mockUploadFiles).toHaveBeenCalledOnce();
    expect(mockUploadFiles.mock.calls[0][0]).toEqual(files);
    expect(mockUploadFiles.mock.calls[0][4]).toBeUndefined();
  });

  it('uploads an explicit empty folder as a directory-only package', async () => {
    const { result, onNotify, onRefreshAfterSuccess } = setup();
    await act(() => result.current.handleUploadFiles([], ['root', 'root/empty']));
    expect(result.current.retentionModalProps.isOpen).toBe(true);
    act(() => result.current.retentionModalProps.onConfirm(30, false));
    await waitFor(() => expect(onNotify).toHaveBeenCalledWith('success', 'Đã tải lên thư mục trống thành công.'));
    expect(mockUploadFiles).toHaveBeenCalledOnce();
    expect(mockUploadFiles.mock.calls[0].slice(0, 3)).toEqual([[], 'destination', ['root', 'root/empty']]);
    expect(onRefreshAfterSuccess).toHaveBeenCalledOnce();
  });

  it('cancels a folder selection without uploading or losing the reset callback', async () => {
    const { result, onResetInputs } = setup();
    await act(() => result.current.handleUploadFiles([fileAt('root/a.txt')]));
    act(() => result.current.retentionModalProps.onCancel());
    expect(result.current.retentionModalProps.isOpen).toBe(false);
    expect(mockUploadFiles).not.toHaveBeenCalled();
    expect(onResetInputs).toHaveBeenCalledOnce();
  });

  it('reports a failed folder package without partial success or a refresh', async () => {
    mockUploadFiles.mockRejectedValue(new Error('Upload failed'));
    const { result, onNotify, onRefreshAfterSuccess, onResetInputs } = setup();
    await act(() => result.current.handleUploadFiles([fileAt('root/a.txt'), fileAt('root/sub/b.txt')]));
    act(() => result.current.retentionModalProps.onConfirm(30, false));
    await waitFor(() => expect(onNotify).toHaveBeenCalledWith('error', 'Upload failed'));
    expect(mockUploadFiles).toHaveBeenCalledOnce();
    expect(onNotify).toHaveBeenCalledOnce();
    expect(onRefreshAfterSuccess).not.toHaveBeenCalled();
    expect(onResetInputs).toHaveBeenCalledOnce();
  });

  it('scales package progress to each member size and completes both upload tasks', async () => {
    const handles = [0, 1].map(() => ({ onProgress: vi.fn(), onDone: vi.fn(), onError: vi.fn() }));
    handles.forEach(handle => mockRegisterRegularUpload.mockReturnValueOnce(handle));
    mockUploadFiles.mockImplementationOnce(async (...args: any[]) => { args[3]({ loaded: 50, total: 100 }); return {}; });
    const { result, onNotify } = setup();
    await act(() => result.current.handleUploadFiles([fileAt('root/a.txt', '1234'), fileAt('root/b.txt', '12345678')]));
    act(() => result.current.retentionModalProps.onConfirm(30, false));
    await waitFor(() => expect(onNotify).toHaveBeenCalledWith('success', expect.any(String)));
    expect(handles[0].onProgress).toHaveBeenCalledWith(2, 4);
    expect(handles[1].onProgress).toHaveBeenCalledWith(4, 8);
    handles.forEach(handle => { expect(handle.onDone).toHaveBeenCalledOnce(); expect(handle.onError).not.toHaveBeenCalled(); });
  });

  it('keeps flat-file replacement separate from the batched new files', async () => {
    mockCheckFileConflicts.mockResolvedValueOnce([
      {
        originalFileName: 'old.txt',
        existingFileId: 'old',
        existingFileName: 'old.txt',
        sizeBytes: 7,
        updatedAt: '2026-12-08T00:00:00Z',
        documentVersion: 1,
        suggestedKeepBothName: 'old (1).txt',
      },
    ]);
    const { result, onNotify } = setup({ existingItems: [{ id: 'old', name: 'old.txt', type: 'file' } as DriveItem] });
    const old = new File(['replace'], 'old.txt');
    const added = [new File(['one'], 'one.txt'), new File(['two'], 'two.txt')];
    await act(() => result.current.handleUploadFiles([old, ...added]));
    expect(result.current.conflictModalProps.isOpen).toBe(true);
    act(() => result.current.conflictModalProps.onResolve('replace', true));
    act(() => result.current.retentionModalProps.onConfirm(60, false));
    await waitFor(() => expect(onNotify).toHaveBeenCalledWith('success', 'Đã tải lên thành công 3 tệp tin!'));
    expect(mockUploadFiles).toHaveBeenCalledTimes(2);
    expect(mockUploadFiles.mock.calls[0][0]).toEqual([old]);
    expect(mockUploadFiles.mock.calls[0][4]).toBe('old');
    expect(mockUploadFiles.mock.calls[0][7]).toBeUndefined();
    expect(mockUploadFiles.mock.calls[1][0]).toEqual(added);
    expect(mockUploadFiles.mock.calls[1][4]).toBeUndefined();
    expect(mockUploadFiles.mock.calls[1][7]).toBe(60);
  });

  it('routes an oversized folder as one selection through the existing tree fallback', async () => {
    const createFolder = vi.fn().mockResolvedValue({ id: 'physical-root' });
    const files = [fileAt('root/a.txt'), fileAt('root/b.txt')];
    files.forEach(file => Object.defineProperty(file, 'size', { value: 60 * 1024 * 1024 }));
    const { result, onNotify } = setup({ createFolder });
    await act(() => result.current.handleUploadFiles(files));
    act(() => result.current.retentionModalProps.onConfirm(30, false));
    await waitFor(() => expect(onNotify).toHaveBeenCalledWith('success', expect.any(String)));
    expect(createFolder).toHaveBeenCalledExactlyOnceWith('root', 'destination', expect.any(Object));
    expect(mockUploadFiles).toHaveBeenCalledTimes(2);
    for (const call of mockUploadFiles.mock.calls) {
      expect(call[1]).toBe('physical-root');
      expect(call[0][0].webkitRelativePath).toBeFalsy();
    }
  });

  it('surfaces error notification instead of success when upload fails', async () => {
    mockUploadFiles.mockRejectedValue(new Error('Lỗi upload giả lập 500'));
    const onNotify = vi.fn();
    const onRefreshAfterSuccess = vi.fn().mockResolvedValue(undefined);

    const Harness: React.FC = () => {
      const { handleUploadFiles, retentionModalProps } = useDriveBatchUpload({
        existingItems: [],
        targetFolderId: null,
        targetLabel: 'Kho thử nghiệm',
        onRefreshAfterSuccess,
        onNotify,
      });

      return (
        <div>
          <button
            type="button"
            onClick={() => {
              const file = new File(['hello'], 'sample.txt', { type: 'text/plain' });
              void handleUploadFiles([file]);
            }}
          >
            TriggerUpload
          </button>
          {retentionModalProps.isOpen && (
            <button
              type="button"
              onClick={() => retentionModalProps.onConfirm(30, false)}
            >
              ConfirmRetention
            </button>
          )}
        </div>
      );
    };

    render(<Harness />);

    fireEvent.click(screen.getByText('TriggerUpload'));
    fireEvent.click(await screen.findByText('ConfirmRetention'));

    await waitFor(() => {
      expect(onNotify).toHaveBeenCalledWith('error', 'Lỗi upload giả lập 500');
    });
    expect(onNotify).not.toHaveBeenCalledWith('success', expect.anything());
    expect(onRefreshAfterSuccess).not.toHaveBeenCalled();
  });

  it('calls backend checkFileConflicts and opens conflict modal when duplicate exists', async () => {
    mockCheckFileConflicts.mockResolvedValue([
      {
        originalFileName: 'debug.txt',
        existingFileId: 'existing-123',
        existingFileName: 'debug.txt',
        sizeBytes: 100,
        updatedAt: '2026-12-08T00:00:00Z',
        documentVersion: 1,
        suggestedKeepBothName: 'debug (1).txt',
      },
    ]);
    mockUploadFiles.mockResolvedValue({ uploaded: [{ id: 'existing-123' }], allSucceeded: true });

    const onNotify = vi.fn();
    const onRefreshAfterSuccess = vi.fn().mockResolvedValue(undefined);

    const Harness: React.FC = () => {
      const { handleUploadFiles, conflictModalProps, retentionModalProps } = useDriveBatchUpload({
        targetFolderId: 'folder-abc',
        targetLabel: 'Kho cá nhân',
        drive: 'personal',
        onRefreshAfterSuccess,
        onNotify,
      });

      return (
        <div>
          <button
            type="button"
            onClick={() => {
              const file = new File(['hello'], 'debug.txt', { type: 'text/plain' });
              void handleUploadFiles([file]);
            }}
          >
            TriggerUpload
          </button>
          {conflictModalProps.isOpen && (
            <div>
              <span>Conflict:{conflictModalProps.conflictingItem?.existingItem.name}</span>
              <button type="button" onClick={() => conflictModalProps.onResolve('replace', false)}>
                ResolveReplace
              </button>
            </div>
          )}
          {retentionModalProps.isOpen && (
            <button type="button" onClick={() => retentionModalProps.onConfirm(30, false)}>
              ConfirmRetention
            </button>
          )}
        </div>
      );
    };

    render(<Harness />);
    fireEvent.click(screen.getByText('TriggerUpload'));

    expect(await screen.findByText('Conflict:debug.txt')).toBeInTheDocument();
    expect(mockCheckFileConflicts).toHaveBeenCalledWith({
      drive: 'personal',
      departmentId: null,
      folderId: 'folder-abc',
      fileNames: ['debug.txt'],
    });

    fireEvent.click(screen.getByText('ResolveReplace'));
    fireEvent.click(await screen.findByText('ConfirmRetention'));

    await waitFor(() => {
      expect(mockUploadFiles).toHaveBeenCalledWith(
        expect.any(Array),
        'folder-abc',
        [],
        expect.any(Function),
        'existing-123',
        'personal',
        undefined,
        undefined
      );
    });
  });
});
