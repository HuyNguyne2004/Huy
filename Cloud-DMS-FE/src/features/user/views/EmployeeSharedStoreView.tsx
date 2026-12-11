import React, { useState, useEffect, useCallback, useRef } from 'react';
import { DriveView } from '@/features/drive/views/DriveView';
import { folderApi } from '@/features/drive/api/folderApi';
import { FolderDto, BreadcrumbItem } from '@/features/drive/types/folder.types';
import { DriveItem } from '@/features/drive/types';
import { UserProfile } from '../types';
import { driveApi, mapFileEntryToDriveItem } from '@/features/drive/api/driveApi';
import { useAuth } from '@/context/AuthContext';
import { UNSCANNED_DOWNLOAD_DISABLED_MESSAGE } from '@/services/download/linkDownload';
import { ArchiveExplorerBoundary } from '@/features/drive/components/ArchiveBrowser';

interface EmployeeSharedStoreViewProps {
  currentUser: UserProfile;
  onShowToast: (message: string, type?: 'success' | 'info' | 'error') => void;
}

export const EmployeeSharedStoreView: React.FC<EmployeeSharedStoreViewProps> = ({
  currentUser,
  onShowToast,
}) => {
  const { user: authUser } = useAuth();
  const departmentId = authUser?.departmentId;

  const [folders, setFolders] = useState<FolderDto[]>([]);
  const [breadcrumb, setBreadcrumb] = useState<BreadcrumbItem[]>([]);
  const [driveItems, setDriveItems] = useState<DriveItem[]>([]);
  const [currentFolderId, setCurrentFolderId] = useState<string | null>(null);
  const [downloadsDisabled, setDownloadsDisabled] = useState(false);
  const [searchQuery, setSearchQuery] = useState('');
  const [archive, setArchive] = useState<DriveItem | null>(null);
  useEffect(() => { setArchive(null); }, [departmentId]);

  // Giu callback trong ref de no khong lot vao deps cua fetch (tranh vong lap fetch).
  const toastRef = useRef(onShowToast);
  toastRef.current = onShowToast;

  const fetchSharedStore = useCallback(async (folderId: string | null) => {
    if (!departmentId) return;
    try {
      const res = await folderApi.getDriveChildren('shared', {
        departmentId,
        folderId: folderId ?? undefined,
      });
      setFolders(res.folders);
      setBreadcrumb(res.breadcrumb);
      if (res.files) {
        setDriveItems(res.files.map((f: any) => mapFileEntryToDriveItem(f, false)));
      }
    } catch (error) {
      console.error('Lỗi nạp Kho chung:', error);
      toastRef.current('Không thể nạp danh sách Kho chung.', 'error');
    }
  }, [departmentId]);

  useEffect(() => {
    fetchSharedStore(currentFolderId);
  }, [currentFolderId, fetchSharedStore]);

  if (!departmentId) {
    return null;
  }

  const handleNavigateFolder = (id: string | null) => {
    setCurrentFolderId(id);
  };

  const handleDownloadItem = async (item: DriveItem, confirmUnscanned?: () => Promise<boolean>) => {
    try {
      onShowToast(`Đang chuẩn bị tải xuống "${item.name}"...`, 'info');
      await driveApi.downloadFile(item.id, item.name, item.archiveKind, confirmUnscanned);
      onShowToast(`Tải xuống "${item.name}" thành công!`, 'success');
    } catch (error: any) {
      if (error?.message === UNSCANNED_DOWNLOAD_DISABLED_MESSAGE) setDownloadsDisabled(true);
      onShowToast(error?.message || 'Không thể tải tệp tin về máy.', 'error');
    }
  };

  return (
    <div className="space-y-4">
      <ArchiveExplorerBoundary file={archive} rootLabel="Kho chung" parentBreadcrumb={breadcrumb}
        onNavigateParent={handleNavigateFolder} onClose={() => setArchive(null)}
        onDownloadPackage={() => archive ? handleDownloadItem(archive) : undefined}>
      <DriveView
        rootLabel="Kho chung"
        items={driveItems}
        currentUser={currentUser}
        currentFolderId={currentFolderId}
        setCurrentFolderId={setCurrentFolderId}
        searchQuery={searchQuery}
        onSearchChange={setSearchQuery}
        activeFilter="all"
        setActiveFilter={() => {}}
        onOpenNewFolderModal={() => {}}
        onOpenItem={item => {
          if (item.archiveKind === 'folder' || item.archiveKind === 'batch'
            || (!item.archiveKind && item.name.toLowerCase().endsWith('.zip'))) setArchive(item);
          else void handleDownloadItem(item);
        }}
        onToggleStar={() => {}}
        onDeleteFile={() => {}}
        onShareItem={() => {}}
        onDownloadItem={handleDownloadItem}
        folders={folders}
        breadcrumb={breadcrumb}
        onNavigateFolder={handleNavigateFolder}
        isReadOnly={true}
        readOnlyBannerText="Kho chung chỉ cho phép xem và tải tệp."
        driveKind="DepartmentShared"
        downloadsDisabled={downloadsDisabled}
        downloadsDisabledReason={UNSCANNED_DOWNLOAD_DISABLED_MESSAGE}
      />
      </ArchiveExplorerBoundary>
    </div>
  );
};
