import React, { useState, useEffect, useCallback, useRef } from 'react';
import { FolderOpen, Trash2 } from 'lucide-react';
import { useDepartment } from '../context/DepartmentContext';
import { useAuth } from '@/context/AuthContext';
import { useOptionalAppContext } from '@/context/AppContext';
import { DriveView } from '@/features/drive/views/DriveView';
import { ArchiveExplorerBoundary } from '@/features/drive/components/ArchiveBrowser';
import { ShareModal, type ShareTarget } from '@/features/drive/components/ShareModal';
import { MoveFolderModal } from '@/features/drive/components/MoveFolderModal';
import { folderApi } from '@/features/drive/api/folderApi';
import { mapDriveChildrenToItems } from './departmentDriveItems';
import { driveApi, formatBytes } from '@/features/drive/api/driveApi';
import { FolderDto, BreadcrumbItem } from '@/features/drive/types/folder.types';
import { DriveCurrentUser, DriveItem, DriveFilter, FileType } from '@/features/drive/types';
import { uploadSelection } from '@/services/upload/large/uploadSelection';
import { useUploadManager, type UploadTarget } from '@/services/upload/large/UploadManagerContext';
import { UNSCANNED_DOWNLOAD_DISABLED_MESSAGE } from '@/services/download/linkDownload';
import { apiErrorMessage } from '../utils/apiErrorMessage';
import { DEFAULT_RETENTION_DAYS } from '@/components/upload/RetentionSelector';
import { UploadRetentionConfirmModal } from '@/components/upload/UploadRetentionConfirmModal';
import { FileConflictModal } from '@/components/upload/FileConflictModal';
import { useFileConflictResolver, type PreparedUploadItem } from '@/features/file-upload';

async function readFileHead(file: File): Promise<Uint8Array> {
  const buffer = await file.slice(0, 65536).arrayBuffer();
  return new Uint8Array(buffer);
}

export const SharedStoreView: React.FC = () => {
  const { departmentId, refreshData } = useDepartment();
  const { user: authUser } = useAuth();
  const { enqueueLarge, reportPendingCount, registerRegularUpload } = useUploadManager();
  // Thùng rác Kho chung có mục riêng trên sidebar ("Thùng rác phòng ban"); ở đây chỉ dẫn sang.
  const setActiveNav = useOptionalAppContext()?.setActiveNav;

  const [currentFolderId, setCurrentFolderId] = useState<string | null>(null);
  const [apiFolders, setApiFolders] = useState<FolderDto[]>([]);
  const [breadcrumb, setBreadcrumb] = useState<BreadcrumbItem[]>([]);
  const [movingFolder, setMovingFolder] = useState<FolderDto | null>(null);
  const [isReadOnly, setIsReadOnly] = useState(false);
  const [driveItems, setDriveItems] = useState<DriveItem[]>([]);
  const [archiveFile, setArchiveFile] = useState<DriveItem | null>(null);
  const [shareItem, setShareItem] = useState<ShareTarget | null>(null);
  // F7: learned reactively from the first UNSCANNED_DOWNLOAD_DISABLED 403
  // this screen sees — not fetched proactively.
  const [downloadsDisabled, setDownloadsDisabled] = useState(false);
  const [searchQuery, setSearchQuery] = useState('');
  const [activeFilter, setActiveFilter] = useState<DriveFilter>('all');
  const [isNewFolderOpen, setIsNewFolderOpen] = useState(false);
  const [newFolderName, setNewFolderName] = useState('');
  const [notification, setNotification] = useState<{ type: 'success' | 'error' | 'info'; message: string } | null>(null);
  const [pendingUpload, setPendingUpload] = useState<{
    items: PreparedUploadItem[];
    directories: string[];
    isDirect: boolean;
  } | null>(null);
  const pendingSharedContextRef = useRef<{ directories: string[]; isDirect: boolean }>({
    directories: [],
    isDirect: false,
  });

  const deptId = departmentId || '';
  const isDepartmentManager = authUser?.role === 'DepartmentAdmin' && authUser.departmentId === deptId;
  const canShare = isDepartmentManager && !isReadOnly;
  const notifTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  useEffect(() => () => { if (notifTimerRef.current) clearTimeout(notifTimerRef.current); }, []);

  const showNotification = (msg: string, type: 'success' | 'error' | 'info' = 'info') => {
    if (notifTimerRef.current) clearTimeout(notifTimerRef.current);
    setNotification({ type, message: msg });
    notifTimerRef.current = setTimeout(() => setNotification(null), 4000);
  };

  // Nap Kho chung bang MOT request duy nhat: GET api/drive/children?drive=shared
  // tra ca folder va file cua kho chung, da scoped theo DriveKind + DriveOwnerId.
  // Truoc day file lay tu getDepartmentFilesApi (listing cap phong ban), nen folder
  // va file co the lech nhau ve folder hien tai.
  const fetchFolders = useCallback(async (folderId: string | null) => {
    if (!deptId) return;
    try {
      let res;
      if (folderId === null) {
        res = await folderApi.getRoot('DepartmentShared', deptId);
        setBreadcrumb([]);
      } else {
        res = await folderApi.getChildren(folderId, 'DepartmentShared', deptId);
        setBreadcrumb(res.breadcrumb);
      }
      setApiFolders(res.folders);
      setIsReadOnly(res.isReadOnly ?? false);
      setDriveItems(
        mapDriveChildrenToItems(res, { ownerFallback: 'Phòng ban' }).filter((i) => i.type === 'file')
      );
    } catch (err) {
      console.error('Lỗi nạp kho chung:', err);
      setDriveItems([]);
    }
  }, [deptId]);


  useEffect(() => {
    fetchFolders(currentFolderId);
  }, [currentFolderId, fetchFolders]);

  const handleNavigateFolder = (id: string | null) => {
    setCurrentFolderId(id);
  };

  const handleRenameFolder = async (folderId: string, newName: string) => {
    try {
      await folderApi.renameFolder(folderId, { name: newName });
      await fetchFolders(currentFolderId);
      showNotification('Đã đổi tên thư mục thành công!', 'success');
    } catch (err: any) {
      showNotification(apiErrorMessage(err, 'Đổi tên thư mục thất bại.'), 'error');
    }
  };

  const handleMoveFolder = (folder: FolderDto) => {
    setMovingFolder(folder);
  };

  const handleConfirmMove = async (targetFolderId: string | null) => {
    if (!movingFolder) return;
    try {
      await folderApi.moveFolder(movingFolder.id, { targetParentFolderId: targetFolderId });
      await fetchFolders(currentFolderId);
      showNotification(`Đã di chuyển thư mục "${movingFolder.name}" thành công!`, 'success');
    } catch (err: any) {
      showNotification(apiErrorMessage(err, 'Di chuyển thư mục thất bại.'), 'error');
    } finally {
      setMovingFolder(null);
    }
  };

  const handleTrashFolder = async (folderId: string) => {
    try {
      await folderApi.trashFolder(folderId);
      await fetchFolders(currentFolderId);
      showNotification('Đã chuyển thư mục vào thùng rác.', 'info');
    } catch (err: any) {
      showNotification(apiErrorMessage(err, 'Không thể xóa thư mục.'), 'error');
    }
  };

  const handleRenameFile = async (fileId: string, name: string) => {
    if (!name.trim()) {
      showNotification('Tên tệp không hợp lệ.', 'error');
      return;
    }
    try {
      await driveApi.renameFile(fileId, name.trim());
      await fetchFolders(currentFolderId);
      showNotification('Đã đổi tên tệp thành công!', 'success');
    } catch (err: any) {
      const msg = err?.response?.data?.message || err?.message || 'Đổi tên tệp thất bại.';
      showNotification(msg, 'error');
    }
  };

  // EARS-26 (v2.0.0): Thư mục bàn giao tại Kho chung không có bước xác nhận tiếp nhận.
  // Đã bỏ handleConfirmHandover và không truyền onConfirmHandover xuống DriveView.

  const uploadSelectionDeps = {
    uploadZip: (files: File[], dirs: string[], target: UploadTarget) =>
      driveApi.uploadFiles(files, target.folderId, dirs, undefined, undefined, target.drive, target.departmentId, target.retentionDays),
    enqueueLarge,
    createFolder: (name: string, parentId: string | null) =>
      folderApi.createFolder({ name, parentFolderId: parentId, driveKind: 'DepartmentShared', driveOwnerId: deptId }),
    reportPendingCount,
    readHead: readFileHead,
  };

  const createUploadDepsWithProgress = () => ({
    ...uploadSelectionDeps,
    uploadZip: async (files: File[], dirs: string[], target: UploadTarget) => {
      const itemHandles = files.map((f) => registerRegularUpload(f));
      try {
        const res = await driveApi.uploadFiles(files, target.folderId, dirs, (e) => {
          if (e.total && e.total > 0) {
            itemHandles.forEach((h) => h.onProgress(e.loaded, e.total));
          }
        }, undefined, target.drive, target.departmentId, target.retentionDays);
        itemHandles.forEach((h) => h.onDone());
        return res;
      } catch (err) {
        itemHandles.forEach((h) => h.onError(err));
        throw err;
      }
    },
  });

  const executeSharedUpload = async (
    preparedItems: PreparedUploadItem[],
    directories: string[],
    isDirect: boolean,
    retentionDays: number = DEFAULT_RETENTION_DAYS
  ) => {
    const deps = createUploadDepsWithProgress();
    try {
      let allQueued = true;
      let anyFailed = false;
      let anyErrorMessage: string | null = null;

      for (const item of preparedItems) {
        if (item.replaceFileId) {
          const LARGE_FILE_THRESHOLD_BYTES = 25 * 1024 * 1024;
          if (item.file.size > LARGE_FILE_THRESHOLD_BYTES) {
            await enqueueLarge(item.file, {
              folderId: currentFolderId,
              drive: 'shared',
              departmentId: deptId,
              replaceFileId: item.replaceFileId,
              retentionDays,
            });
          } else {
            allQueued = false;
            const handle = registerRegularUpload(item.file);
            try {
              await driveApi.uploadFiles(
                [item.file],
                currentFolderId,
                [],
                (e) => {
                  if (e.total && e.total > 0) handle.onProgress(e.loaded, e.total);
                },
                item.replaceFileId,
                'shared',
                deptId,
                retentionDays
              );
              handle.onDone();
            } catch (err) {
              handle.onError(err);
              throw err;
            }
          }
          continue;
        }

        const result = await uploadSelection(
          [item.file],
          directories,
          { folderId: currentFolderId, drive: 'shared', departmentId: deptId, retentionDays },
          deps
        );
        if (!result.queued) allQueued = false;
        if (result.error) {
          anyFailed = true;
          anyErrorMessage = result.error.message;
        } else if (result.items.some((i) => !i.ok)) {
          anyFailed = true;
        }
      }

      if (!allQueued) await fetchFolders(currentFolderId);
      if (anyErrorMessage) {
        showNotification(anyErrorMessage, 'error');
      } else if (allQueued && !anyFailed) {
        showNotification('Tệp đang được tải lên nền. Bạn có thể tiếp tục làm việc.', 'info');
      } else if (anyFailed) {
        showNotification(isDirect ? 'Một số tệp tải lên trực tiếp thất bại.' : 'Một số tệp tải lên thất bại.', 'error');
      } else {
        showNotification(isDirect ? 'Tải lên trực tiếp thành công!' : 'Tải lên tệp thành công!', 'success');
      }
    } catch (err: any) {
      showNotification(
        err?.response?.data?.message || (isDirect ? 'Tải lên trực tiếp thất bại.' : 'Tải lên thất bại.'),
        'error'
      );
    }
  };

  const { inspectAndResolveConflicts, conflictModalProps } = useFileConflictResolver({
    onReadyToUpload: (prepared) => {
      const ctx = pendingSharedContextRef.current;
      setPendingUpload({ items: prepared, directories: ctx.directories, isDirect: ctx.isDirect });
    },
    onError: (err: any) => {
      showNotification(err?.response?.data?.message || err?.message || 'Không thể kiểm tra trùng tên tệp.', 'error');
    },
  });

  const handleUploadFiles = async (fileList: FileList, directories: string[] = []) => {
    const filesArray = Array.from(fileList);
    if (filesArray.length === 0 && directories.length === 0) return;
    pendingSharedContextRef.current = { directories, isDirect: false };
    await inspectAndResolveConflicts(filesArray, {
      drive: 'shared',
      departmentId: deptId,
      folderId: currentFolderId,
    });
  };

  const handleUploadDirectFiles = async (fileList: FileList) => {
    const filesArray = Array.from(fileList);
    if (filesArray.length === 0) return;
    pendingSharedContextRef.current = { directories: [], isDirect: true };
    await inspectAndResolveConflicts(filesArray, {
      drive: 'shared',
      departmentId: deptId,
      folderId: currentFolderId,
    });
  };

  const handleCreateFolder = async () => {
    if (!newFolderName.trim() || !deptId) return;
    try {
      await folderApi.createFolder({
        name: newFolderName.trim(),
        parentFolderId: currentFolderId,
        driveKind: 'DepartmentShared',
        driveOwnerId: deptId,
      });
      setNewFolderName('');
      setIsNewFolderOpen(false);
      await fetchFolders(currentFolderId);
      showNotification('Đã tạo thư mục mới!', 'success');
    } catch (err: any) {
      showNotification(err?.response?.data?.message || 'Tạo thư mục thất bại.', 'error');
    }
  };

  const currentUser: DriveCurrentUser = {
    id: authUser?.id || '',
    fullName: authUser?.fullName || 'Trưởng phòng',
    email: authUser?.email || '',
  };

  if (!deptId) {
    return (
      <div className="flex items-center justify-center h-48 text-slate-500 text-sm">
        Chưa thiết lập phòng ban.
      </div>
    );
  }

  return (
    <div className="space-y-4 animate-in fade-in duration-200">
      {/* Header */}
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3 pb-4 border-b border-slate-200/80">
        <div className="flex items-center gap-3">
          <div className="w-9 h-9 rounded-xl bg-indigo-50 text-indigo-600 flex items-center justify-center">
            <FolderOpen className="w-5 h-5" />
          </div>
          <div>
            <h2 className="text-xl font-bold text-slate-900 tracking-tight">Kho chung phòng ban</h2>
            <p className="text-xs text-slate-500">Tài liệu và thư mục dùng chung cho toàn bộ phòng ban</p>
          </div>
        </div>
        {setActiveNav && isDepartmentManager && (
          <button
            onClick={() => setActiveNav('trash')}
            className="inline-flex items-center gap-1.5 px-3 py-1.5 border border-rose-200 text-rose-600 hover:bg-rose-50 rounded-full text-xs font-semibold transition-colors cursor-pointer self-start sm:self-auto"
          >
            <Trash2 className="w-3.5 h-3.5" />
            <span>Thùng rác phòng ban</span>
          </button>
        )}
      </div>

      {/* Notification */}
      {notification && (
        <div className={`p-3 rounded-xl border flex items-center justify-between text-xs font-semibold animate-in fade-in ${notification.type === 'success' ? 'bg-emerald-50 text-emerald-800 border-emerald-200'
            : notification.type === 'error' ? 'bg-rose-50 text-rose-800 border-rose-200'
              : 'bg-blue-50 text-blue-800 border-blue-200'
          }`}>
          <span>{notification.message}</span>
          <button onClick={() => setNotification(null)} className="ml-4 text-slate-400 hover:text-slate-600 cursor-pointer">✕</button>
        </div>
      )}

      <ArchiveExplorerBoundary file={archiveFile} onClose={() => setArchiveFile(null)} rootLabel="Kho chung"
        onPackageUpdated={() => { void fetchFolders(currentFolderId); void refreshData(); }}
        parentBreadcrumb={breadcrumb} onNavigateParent={handleNavigateFolder}
        onDownloadPackage={() => archiveFile ? driveApi.downloadFile(archiveFile.id, archiveFile.name, archiveFile.archiveKind) : undefined}>
      {/* TODO: replace with shared-store scoped file listing when BE endpoint available */}
      <DriveView
        rootLabel="Kho chung"
        items={driveItems}
        currentUser={currentUser}
        currentFolderId={currentFolderId}
        setCurrentFolderId={setCurrentFolderId}
        searchQuery={searchQuery}
        onSearchChange={setSearchQuery}
        activeFilter={activeFilter}
        setActiveFilter={setActiveFilter}
        onUploadFile={handleUploadFiles}
        onUploadDirectFile={handleUploadDirectFiles}
        onOpenNewFolderModal={() => setIsNewFolderOpen(true)}
        onOpenItem={(item) => {
          if (item.archiveKind === 'folder' || item.archiveKind === 'batch'
            || (!item.archiveKind && item.name.toLowerCase().endsWith('.zip'))) setArchiveFile(item);
          else void driveApi.downloadFile(item.id, item.name, item.archiveKind)
            .catch(() => showNotification('Không thể tải xuống tệp.', 'error'));
        }}
        onToggleStar={() => { }}
        onDeleteFile={async (id) => {
          try {
            await driveApi.moveToTrash(id);
            await fetchFolders(currentFolderId);
            showNotification('Đã chuyển tệp vào thùng rác.', 'info');
          } catch (err: any) {
            showNotification(apiErrorMessage(err, 'Không thể xoá tệp.'), 'error');
          }
        }}
        onShareItem={(item) => { if (canShare) setShareItem(item); }}
        onShareFolder={canShare ? (folder) => setShareItem({ id: folder.id, name: folder.name, type: 'folder' }) : undefined}
        downloadsDisabled={downloadsDisabled}
        downloadsDisabledReason={UNSCANNED_DOWNLOAD_DISABLED_MESSAGE}
        onDownloadItem={async (item, confirmUnscanned) => {
          try {
            await driveApi.downloadFile(item.id, item.name, item.archiveKind, confirmUnscanned);
          } catch (error: any) {
            if (error?.message === UNSCANNED_DOWNLOAD_DISABLED_MESSAGE) setDownloadsDisabled(true);
            showNotification(error?.message || 'Không thể tải xuống tệp.', 'error');
          }
        }}
        folders={apiFolders}
        breadcrumb={breadcrumb}
        onNavigateFolder={handleNavigateFolder}
        onRenameFolder={handleRenameFolder}
        onMoveFolder={handleMoveFolder}
        onTrashFolder={handleTrashFolder}
        onRenameFile={handleRenameFile}
        driveKind="DepartmentShared"
        driveOwnerId={deptId}
        isReadOnly={isReadOnly || !isDepartmentManager}
        onRefreshItems={() => fetchFolders(currentFolderId)}
      />
      </ArchiveExplorerBoundary>

      {shareItem && canShare && (
        <ShareModal key={`${shareItem.type}:${shareItem.id}`} item={shareItem}
          onClose={() => setShareItem(null)}
          onShareSuccess={(message) => showNotification(message, 'success')}
          onChanged={() => { void fetchFolders(currentFolderId); }} />
      )}

      {/* New Folder Modal */}
      {isNewFolderOpen && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-xs p-4">
          <div className="bg-white rounded-2xl shadow-2xl border border-slate-200 w-full max-w-sm overflow-hidden animate-in fade-in zoom-in-95 duration-150">
            <div className="p-5 border-b border-slate-100 flex items-center justify-between">
              <h3 className="font-bold text-slate-900 text-base">Tạo thư mục mới</h3>
              <button onClick={() => setIsNewFolderOpen(false)} className="text-slate-400 hover:text-slate-600 p-1 rounded-lg hover:bg-slate-100 cursor-pointer">✕</button>
            </div>
            <div className="p-5 space-y-4">
              <input
                type="text"
                value={newFolderName}
                onChange={(e) => setNewFolderName(e.target.value)}
                onKeyDown={(e) => e.key === 'Enter' && handleCreateFolder()}
                placeholder="Tên thư mục..."
                autoFocus
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm focus:outline-none focus:ring-2 focus:ring-indigo-500"
              />
              <div className="flex items-center justify-end gap-2">
                <button onClick={() => setIsNewFolderOpen(false)} className="px-4 py-2 text-xs font-semibold text-slate-600 bg-slate-100 hover:bg-slate-200 rounded-lg transition-colors cursor-pointer">Huỷ</button>
                <button onClick={handleCreateFolder} disabled={!newFolderName.trim()} className="px-4 py-2 text-xs font-semibold rounded-lg text-white bg-indigo-600 hover:bg-indigo-700 shadow-sm transition-colors cursor-pointer disabled:opacity-50">Tạo</button>
              </div>
            </div>
          </div>
        </div>
      )}

      {/* Move Folder Modal */}
      <MoveFolderModal
        isOpen={!!movingFolder}
        item={movingFolder ? { id: movingFolder.id, name: movingFolder.name, type: 'folder' } : null}
        driveKind="DepartmentShared"
        driveOwnerId={deptId}
        onClose={() => setMovingFolder(null)}
        onMove={handleConfirmMove}
      />

      <FileConflictModal {...conflictModalProps} />

      <UploadRetentionConfirmModal
        isOpen={pendingUpload !== null}
        fileCount={pendingUpload?.items.length ?? 0}
        directoryCount={pendingUpload?.directories.length ?? 0}
        totalBytes={pendingUpload?.items.reduce((sum, i) => sum + i.file.size, 0) ?? 0}
        fileNames={pendingUpload?.items.map((i) => i.file.name) ?? []}
        targetLabel="Kho chung phòng ban"
        onCancel={() => setPendingUpload(null)}
        onConfirm={(retentionDays) => {
          const batch = pendingUpload;
          setPendingUpload(null);
          if (batch) {
            void executeSharedUpload(batch.items, batch.directories, batch.isDirect, retentionDays);
          }
        }}
      />
    </div>
  );
};
