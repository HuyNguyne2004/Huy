import type { ShareTarget } from '@/features/drive/components/ShareModal';
import { ArchiveExplorerBoundary } from '@/features/drive/components/ArchiveBrowser';
import React, { useState, useEffect, useCallback, useRef } from 'react';
import { getMeApi } from '@/features/auth/api/authApi';
import {
  DriveView,
  DriveTrashView,
  SharedFilesView,
  MoveFolderModal,
  NewFolderModal,
  ShareModal,
  FolderDto,
  BreadcrumbItem,
  folderApi,
  driveApi,
  DriveFilter,
  DriveItem,
} from '@/features/drive';
import {
  StorageView,
  ProfileView,
  EmployeeSharedStoreView,
} from './views';
import { AiNotebookView } from '@/features/ai-chat/views/AiNotebookView';
import { AdjustQuotaModal } from './components';
import {
  DepartmentQuota,
  PersonalStorageQuotaDto,
  UserActivity,
  UserProfile,
  UserNavTab,
} from './types';
import {
  HardDrive,
  FolderLock,
  Share2,
  Building2,
  User,
  Search,
  Trash2,
  X,
} from 'lucide-react';
import { userApi } from './api/userApi';
import { UNSCANNED_DOWNLOAD_DISABLED_MESSAGE } from '@/services/download/linkDownload';
import { useAppContext } from '@/context/AppContext';
import { useAuth } from '@/context/AuthContext';
import { PendingUploadsSection } from '@/components/upload/PendingUploadsSection';
import { DriveUploadModals, useDriveBatchUpload } from '@/features/file-upload';

const DEFAULT_USER_PROFILE: UserProfile = {
  id: '',
  fullName: 'Người dùng',
  email: '',
  jobTitle: 'Nhân viên',
  department: 'Phòng ban',
  role: 'User',
  phone: '',
  location: 'Việt Nam',
  timezone: 'GMT+7',
  avatarUrl: '',
  storageQuotaGB: 10,
  storageUsedGB: 0,
  twoFactorEnabled: false,
  joinedDate: '',
  lastLogin: 'Hôm nay',
};

const loadUserActivities = (userId?: string): UserActivity[] => {
  try {
    const key = `dms_user_activities_${userId || 'default'}`;
    const data = localStorage.getItem(key);
    return data ? JSON.parse(data) : [];
  } catch {
    return [];
  }
};

const saveUserActivities = (userId: string | undefined, list: UserActivity[]) => {
  try {
    const key = `dms_user_activities_${userId || 'default'}`;
    localStorage.setItem(key, JSON.stringify(list.slice(0, 50)));
  } catch { }
};

export const UserPortal: React.FC = () => {
  const { user: authUser } = useAuth();
  const { activeNav, setActiveNav, searchQuery, setSearchQuery } = useAppContext();
  const [activeTab, setActiveTab] = useState<UserNavTab>('documents');
  const [profileActiveTab, setProfileActiveTab] = useState<'info' | 'storage' | 'security' | 'activity'>('info');
  const [activeFilter, setActiveFilter] = useState<DriveFilter>('all');
  const [currentUser, setCurrentUser] = useState<UserProfile>(() => ({
    ...DEFAULT_USER_PROFILE,
    id: authUser?.id || '',
    fullName: authUser?.fullName || 'Người dùng',
    email: authUser?.email || '',
    role: authUser?.role || 'User',
  }));

  useEffect(() => {
    if (authUser) {
      setCurrentUser((prev) => ({
        ...prev,
        id: authUser.id || prev.id,
        fullName: authUser.fullName || prev.fullName,
        email: authUser.email || prev.email,
        role: authUser.role || prev.role,
      }));
    }
  }, [authUser]);

  const [driveItems, setDriveItems] = useState<DriveItem[]>([]);
  const [personalQuota, setPersonalQuota] = useState<PersonalStorageQuotaDto | null>(null);
  const [isLoadingItems, setIsLoadingItems] = useState(false);
  // Danh sách hiện tại đến từ API tìm kiếm lai của server, không phải liệt kê thư mục.
  // DriveView dùng cờ này để không lọc lại theo tên và ném mất kết quả tìm theo nội dung.
  const [isServerSearch, setIsServerSearch] = useState(false);
  const [departmentQuotas, setDepartmentQuotas] = useState<DepartmentQuota[]>([]);
  const [activities, setActivities] = useState<UserActivity[]>(() => loadUserActivities(authUser?.id));

  useEffect(() => {
    if (authUser?.id) {
      setActivities(loadUserActivities(authUser.id));
    }
  }, [authUser?.id]);

  const addActivity = useCallback((action: UserActivity['action'], targetName: string) => {
    const newActivity: UserActivity = {
      id: `act-${Date.now()}-${Math.random().toString(36).substring(2, 7)}`,
      action,
      targetName,
      timestamp: new Date().toLocaleString('vi-VN'),
      ipAddress: '127.0.0.1 (Local Client)',
      device: navigator.userAgent.includes('Windows') ? 'Windows Web Client' : 'Web Browser',
    };
    setActivities((prev) => {
      const updated = [newActivity, ...prev];
      saveUserActivities(authUser?.id, updated);
      return updated;
    });
  }, [authUser?.id]);
  const [currentFolderId, setCurrentFolderId] = useState<string | null>(null);
  const [apiFolders, setApiFolders] = useState<FolderDto[]>([]);
  const [breadcrumb, setBreadcrumb] = useState<BreadcrumbItem[]>([]);
  const [movingFolder, setMovingFolder] = useState<FolderDto | null>(null);
  const [isReadOnly, setIsReadOnly] = useState(false);
  // F7: learned reactively from the first UNSCANNED_DOWNLOAD_DISABLED 403
  // this screen sees — not fetched proactively.
  const [downloadsDisabled, setDownloadsDisabled] = useState(false);

  // Modals state
  const [archiveFile, setArchiveFile] = useState<DriveItem | null>(null);
  useEffect(() => { setArchiveFile(null); }, [activeTab, authUser?.id]);
  const [shareItem, setShareItem] = useState<ShareTarget | null>(null);
  const [isNewFolderOpen, setIsNewFolderOpen] = useState(false);
  const [isAdjustQuotaOpen, setIsAdjustQuotaOpen] = useState(false);
  const [selectedDeptForQuota, setSelectedDeptForQuota] = useState<DepartmentQuota | null>(null);

  // Notification Banner State
  const [notification, setNotification] = useState<{ type: 'success' | 'info' | 'error'; message: string } | null>(null);

  const showNotification = useCallback((message: string, type: 'success' | 'info' | 'error' = 'success') => {
    setNotification({ type, message });
    setTimeout(() => {
      setNotification(null);
    }, 4000);
  }, []);

  // Nạp danh sách file từ backend (My Drive)
  const fetchDriveItems = useCallback(async (folderId: string | null = null, search?: string) => {
    try {
      setIsLoadingItems(true);
      const term = search?.trim();
      if (term) {
        // Có từ khoá thì gọi tìm kiếm lai. Trước đây chỗ này truyền từ khoá vào danh sách
        // thư mục, mà danh sách chỉ khớp theo TÊN tệp — nên endpoint tìm kiếm lai của
        // backend chưa bao giờ được giao diện gọi tới, và tìm theo nội dung không bao giờ
        // ra kết quả dù chỉ mục đã có đầy đủ.
        const result = await driveApi.searchFiles(term, folderId);
        setDriveItems(result.items);
        setIsServerSearch(true);
        if (result.degraded) {
          console.warn('[search] chạy ở chế độ hạn chế:', result.modeUsed, result.warnings);
        }
      } else {
        const items = await driveApi.getDriveItems(folderId);
        setDriveItems(items);
        setIsServerSearch(false);
      }
    } catch (error) {
      console.error('Lỗi nạp tệp tin:', error);
      showNotification('Không thể nạp danh sách tệp tin từ máy chủ.', 'error');
    } finally {
      setIsLoadingItems(false);
    }
  }, []);

  // Nạp hạn mức dung lượng cá nhân từ backend
  const fetchPersonalQuota = useCallback(async () => {
    try {
      const [quota, me] = await Promise.all([userApi.getMyQuota(), getMeApi()]);
      if (quota) {
        setPersonalQuota(quota);
        const quotaBytes = (quota as any)?.quotaBytes ?? (quota as any)?.QuotaBytes ?? 0;
        const usedBytes = (quota as any)?.usedBytes ?? (quota as any)?.UsedBytes ?? 0;
        const quotaGB = parseFloat((quotaBytes / (1024 * 1024 * 1024)).toFixed(2));
        const usedGB = parseFloat((usedBytes / (1024 * 1024 * 1024)).toFixed(2));
        const deptName = quota.departmentName || (quota as any)?.DepartmentName;
        setCurrentUser((prev) => ({
          ...prev,
          fullName: quota.fullName || (quota as any)?.FullName || prev.fullName,
          department: deptName || prev.department,
          storageQuotaGB: quotaGB,
          storageUsedGB: usedGB,
          phone: me.phoneNumber ?? prev.phone,
          jobTitle: me.jobTitle ?? prev.jobTitle,
          location: me.location ?? prev.location,
          timezone: me.timezone ?? prev.timezone,
        }));
      }
    } catch (error) {
      console.warn('Không thể nạp hạn mức Quota từ máy chủ:', error);
    }
  }, []);

  // Nạp thư mục từ backend theo currentFolderId
  const fetchFolders = useCallback(async (folderId: string | null) => {
    if (!authUser?.id) return;
    try {
      let res;
      if (folderId === null) {
        res = await folderApi.getRoot('Personal', authUser.id);
        setBreadcrumb([]);
      } else {
        res = await folderApi.getChildren(folderId);
        setBreadcrumb(res.breadcrumb);
      }
      setApiFolders(res.folders);
      setIsReadOnly(res.isReadOnly ?? false);
    } catch (error) {
      console.error('Lỗi nạp thư mục:', error);
    }
  }, [authUser?.id]);

  useEffect(() => {
    fetchFolders(currentFolderId);
  }, [currentFolderId, fetchFolders]);

  const handleNavigateFolder = (id: string | null, pushToHistory = true) => {
    if (id === currentFolderId) return;
    if (pushToHistory && typeof window !== 'undefined') {
      window.history.pushState(
        { dmsUserFolderNav: true, userId: authUser?.id, folderId: id },
        ''
      );
    }
    setCurrentFolderId(id);
  };

  useEffect(() => {
    if (typeof window !== 'undefined' && !window.history.state?.dmsUserFolderNav) {
      window.history.replaceState(
        { dmsUserFolderNav: true, userId: authUser?.id, folderId: null },
        ''
      );
    }

    const handlePopState = (e: PopStateEvent) => {
      const state = e.state;
      if (state && state.dmsUserFolderNav) {
        setCurrentFolderId(state.folderId ?? null);
      } else if (currentFolderId !== null) {
        setCurrentFolderId(null);
      }
    };

    window.addEventListener('popstate', handlePopState);
    return () => window.removeEventListener('popstate', handlePopState);
  }, [authUser?.id, currentFolderId]);

  const handleRenameFolder = async (folderId: string, newName: string) => {
    try {
      await folderApi.renameFolder(folderId, { name: newName });
      await fetchFolders(currentFolderId);
      showNotification('Đã đổi tên thư mục thành công!', 'success');
    } catch (error: any) {
      const msg = error?.response?.data?.message || 'Đổi tên thư mục thất bại.';
      showNotification(msg, 'error');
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
    } catch (error: any) {
      const msg = error?.response?.data?.message || error?.message || 'Di chuyển thư mục thất bại.';
      showNotification(msg, 'error');
    } finally {
      setMovingFolder(null);
    }
  };

  const handleTrashFolder = async (folderId: string) => {
    try {
      await folderApi.trashFolder(folderId);
      await Promise.all([fetchFolders(currentFolderId), fetchDriveItems(currentFolderId)]);
      showNotification('Đã chuyển thư mục vào thùng rác.', 'info');
    } catch (error: any) {
      const msg = error?.response?.data?.error || error?.response?.data?.errors?.[0] || error?.response?.data?.message || error?.message || 'Không thể xóa thư mục.';
      showNotification(msg, 'error');
    }
  };

  // Xác nhận tiếp nhận bàn giao (F2)
  const handleConfirmHandover = async (folderId: string) => {
    try {
      await folderApi.confirmHandover(folderId);
      await fetchFolders(currentFolderId);
      showNotification('Đã tiếp nhận bàn giao.', 'success');
    } catch (error: any) {
      const msg = error?.response?.data?.message || error?.message || 'Xác nhận tiếp nhận bàn giao thất bại.';
      showNotification(msg, 'error');
    }
  };

  // Đổi tên tệp (F2b)
  const handleRenameFile = async (fileId: string, name: string) => {
    if (!name.trim()) {
      showNotification('Tên tệp không hợp lệ.', 'error');
      return;
    }
    try {
      await driveApi.renameFile(fileId, name.trim());
      await fetchDriveItems(currentFolderId, searchQuery);
      showNotification('Đã đổi tên tệp thành công!', 'success');
    } catch (error: any) {
      const msg = error?.response?.data?.message || error?.message || 'Đổi tên tệp thất bại.';
      showNotification(msg, 'error');
    }
  };

  // Đồng bộ trạng thái điều hướng khi người dùng bấm Menu bên trái (Sidebar)
  useEffect(() => {
    if (activeNav === 'trash') {
      setActiveTab('documents');
      setActiveFilter('trash');
    } else if (activeNav === 'dashboard') {
      setActiveTab('documents');
      setActiveFilter('all');
    } else if (activeNav === 'storage-providers') {
      setActiveTab('storage');
    } else if (activeNav === 'settings') {
      setActiveTab('profile');
      setProfileActiveTab('info');
    } else if (activeNav === 'shared') {
      setActiveTab('shared');
      setActiveFilter('all');
    } else if (activeNav === 'shared-store') {
      setActiveTab('shared-store');
    } else if (activeNav === 'ai-notebook') {
      setActiveTab('ai-notebook');
    }
  }, [activeNav]);

  const handleFilterChange = (filter: DriveFilter) => {
    setActiveFilter(filter);
    if (filter === 'trash') {
      setActiveNav('trash');
    } else if (activeNav === 'trash') {
      setActiveNav('dashboard');
    }
  };

  // Tự động load dữ liệu khi thay đổi tab lọc, thư mục hoặc từ khóa tìm kiếm.
  //
  // Có debounce cho từ khoá: trước đây mỗi phím gõ bắn một request, "thiet bi van phong"
  // tạo 18 lệnh gọi. Với tìm kiếm lai thì mỗi lệnh gọi kéo theo một lần nhúng vector và
  // một truy vấn Qdrant, nên gõ nhanh vừa tốn tài nguyên vừa dễ chạm rate limit
  // 'file-search' của backend — và khi bị chặn thì tìm kiếm im lặng không ra gì.
  //
  // Đổi thư mục hay đổi tab lọc thì chạy ngay, không chờ: đó là thao tác dứt khoát của
  // người dùng chứ không phải đang gõ dở.
  useEffect(() => {
    if (activeFilter === 'trash') return;

    const term = searchQuery?.trim() ?? '';
    if (term.length === 0) {
      fetchDriveItems(currentFolderId, '');
      return;
    }

    const timer = setTimeout(() => {
      fetchDriveItems(currentFolderId, term);
    }, 350);
    return () => clearTimeout(timer);
  }, [activeFilter, currentFolderId, fetchDriveItems, searchQuery]);

  useEffect(() => {
    fetchPersonalQuota();
  }, [fetchPersonalQuota]);

  const { handleUploadFiles, conflictModalProps, retentionModalProps } = useDriveBatchUpload({
    existingItems: driveItems,
    targetFolderId: currentFolderId,
    targetLabel: 'Kho lưu trữ cá nhân',
    drive: 'personal',
    createFolder: (name, parentId) => driveApi.createFolder(name, parentId),
    onStartUpload: (count) => showNotification(`Đang tải lên ${count} tệp tin...`, 'info'),
    onRefreshAfterSuccess: async () => {
      await fetchDriveItems(currentFolderId);
      await fetchPersonalQuota();
    },
    onNotify: (type, message) => showNotification(type === 'error' ? `Lỗi: ${message}` : message, type),
    onSuccessSummary: (_count, items) => {
      addActivity('upload', items.length === 1 ? items[0].file.name : `${items.length} tệp tin`);
    },
  });

  // Xử lý tạo thư mục mới
  const handleCreateFolder = async (name: string, department: string, parentFolderId?: string | null) => {
    try {
      const folderId = parentFolderId !== undefined ? parentFolderId : currentFolderId;
      await driveApi.createFolder(name, folderId);
      await fetchDriveItems(currentFolderId);
      await fetchFolders(currentFolderId);
      addActivity('share', `Tạo thư mục: ${name}`);
      showNotification(`Đã tạo thư mục "${name}" thành công!`, 'success');
    } catch (error: any) {
      const message = error?.response?.data?.detail || error?.response?.data?.error
        || error?.message || 'Không thể tạo thư mục.';
      showNotification(message, 'error');
      throw error;
    }
  };

  // Xử lý gắn dấu sao
  const handleToggleStar = async (id: string) => {
    const item = driveItems.find((i) => i.id === id);
    if (!item) return;
    const newStarred = !item.starred;

    setDriveItems((prev) =>
      prev.map((i) => (i.id === id ? { ...i, starred: newStarred } : i))
    );

    try {
      await driveApi.toggleStar(id, newStarred);
      showNotification(newStarred ? 'Đã thêm vào mục gắn dấu sao' : 'Đã bỏ dấu sao', 'info');
    } catch (error) {
      console.warn('Endpoint toggleStar chưa hỗ trợ, giữ thay đổi local UI');
    }
  };

  // Xử lý xóa mềm tệp tin (chuyển vào thùng rác - DELETE /api/files/{id})
  const handleDeleteItem = async (id: string) => {
    try {
      await driveApi.moveToTrash(id);
      // Loại bỏ khỏi danh sách My Drive
      setDriveItems((prev) => prev.filter((item) => item.id !== id));
      addActivity('delete', 'Chuyển tài liệu vào thùng rác');
      showNotification('Đã chuyển tài liệu vào thùng rác.', 'info');
      await fetchPersonalQuota();
    } catch (error: any) {
      console.error('Lỗi khi xóa tài liệu:', error);
      const errMsg = error?.response?.data?.message || error?.message || 'Không thể xóa tài liệu.';
      showNotification(errMsg, 'error');
    }
  };

  // Xử lý tải xuống tệp tin an toàn (GET /api/files/{id}/download)
  const handleDownloadItem = async (item: DriveItem, confirmUnscanned?: () => Promise<boolean>) => {
    try {
      showNotification(`Đang chuẩn bị tải xuống "${item.name}"...`, 'info');
      await driveApi.downloadFile(item.id, item.name, item.archiveKind, confirmUnscanned);
      addActivity('download', item.name);
      showNotification(`Tải xuống "${item.name}" thành công!`, 'success');
    } catch (error: any) {
      console.error('Lỗi tải tệp tin:', error);
      if (error?.message === UNSCANNED_DOWNLOAD_DISABLED_MESSAGE) {
        setDownloadsDisabled(true);
      }
      showNotification(error?.message || 'Không thể tải tệp tin về máy.', 'error');
    }
  };

  const handleSaveDepartmentQuota = (deptId: string, newQuotaGB: number) => {
    setDepartmentQuotas((prev) =>
      prev.map((q) => {
        if (q.id === deptId) {
          const used = q.usedSpaceGB;
          const available = Math.max(0, newQuotaGB - used);
          const usagePercent = Math.round((used / newQuotaGB) * 100);
          return {
            ...q,
            allocatedQuotaGB: newQuotaGB,
            availableSpaceGB: available,
            usagePercent,
          };
        }
        return q;
      })
    );
    showNotification('Đã cập nhật hạn mức lưu trữ phòng ban thành công!', 'success');
  };

  const handleUpdateUserProfile = (updated: Partial<UserProfile>) => {
    setCurrentUser((prev) => ({ ...prev, ...updated }));
    addActivity('edit_profile', 'Cập nhật thông tin tài khoản');
  };

  return (
    <div className="space-y-6">
      {/* Toast Alert */}
      {notification && (
        <div
          className={`p-4 rounded-xl border flex items-center justify-between text-xs font-semibold animate-in fade-in zoom-in-95 ${notification.type === 'success'
              ? 'bg-emerald-50 text-emerald-800 border-emerald-200'
              : notification.type === 'error'
                ? 'bg-rose-50 text-rose-800 border-rose-200'
                : 'bg-blue-50 text-blue-800 border-blue-200'
            }`}
        >
          <span>{notification.message}</span>
          <button
            onClick={() => setNotification(null)}
            className="text-slate-400 hover:text-slate-600 font-bold ml-4 cursor-pointer"
          >
            ✕
          </button>
        </div>
      )}

      {/* Main Tab View */}
      <ArchiveExplorerBoundary file={archiveFile} onClose={() => setArchiveFile(null)}
        onPackageUpdated={() => { void fetchDriveItems(currentFolderId); void fetchPersonalQuota(); }}
        rootLabel={activeTab === 'shared' ? 'Được chia sẻ' : 'Drive của tôi'}
        parentBreadcrumb={activeTab === 'documents' ? breadcrumb : []}
        onNavigateParent={activeTab === 'documents' ? handleNavigateFolder : undefined}
        onDownloadPackage={() => archiveFile ? handleDownloadItem(archiveFile) : undefined}>
      <div className="tab-content-area">
        {activeTab === 'documents' && <PendingUploadsSection />}

        {activeTab === 'documents' && activeFilter === 'trash' && (
          <DriveTrashView
            driveKind="Personal"
            driveOwnerId={authUser?.id ?? ''}
          />
        )}

        {activeTab === 'documents' && activeFilter !== 'trash' && (
          <DriveView
            items={driveItems}
            currentUser={currentUser}
            currentFolderId={currentFolderId}
            setCurrentFolderId={handleNavigateFolder}
            searchQuery={searchQuery}
            onSearchChange={setSearchQuery}
            serverSearched={isServerSearch}
            activeFilter={activeFilter}
            setActiveFilter={handleFilterChange}
            onUploadFile={handleUploadFiles}
            onOpenNewFolderModal={() => setIsNewFolderOpen(true)}
            onOpenItem={(file) => { if ((file.archiveKind === 'folder' || file.archiveKind === 'batch' || (!file.archiveKind && file.name.toLowerCase().endsWith('.zip')))) setArchiveFile(file); else void handleDownloadItem(file); }}
            onToggleStar={handleToggleStar}
            onDeleteFile={handleDeleteItem}
            onShareItem={(item) => setShareItem(item)}
            downloadsDisabled={downloadsDisabled}
            downloadsDisabledReason={UNSCANNED_DOWNLOAD_DISABLED_MESSAGE}
            onDownloadItem={handleDownloadItem}
            folders={apiFolders}
            breadcrumb={breadcrumb}
            onNavigateFolder={handleNavigateFolder}
            onRenameFolder={handleRenameFolder}
            onMoveFolder={handleMoveFolder}
            onTrashFolder={handleTrashFolder}
            onShareFolder={(folder) => setShareItem({ id: folder.id, name: folder.name, type: 'folder' })}
            isReadOnly={isReadOnly}
            onConfirmHandover={handleConfirmHandover}
            onRenameFile={handleRenameFile}
            onRefreshItems={() => fetchDriveItems(currentFolderId)}
          />
        )}

        {activeTab === 'shared-store' && (
          <EmployeeSharedStoreView
            currentUser={currentUser}
            onShowToast={showNotification}
          />
        )}

        {activeTab === 'shared' && (
          <SharedFilesView
            onOpenItem={(file) => { if ((file.archiveKind === 'folder' || file.archiveKind === 'batch' || (!file.archiveKind && file.name.toLowerCase().endsWith('.zip')))) setArchiveFile(file); else void handleDownloadItem(file); }}
            onDownloadItem={handleDownloadItem}
            onShowToast={showNotification}
          />
        )}

        {activeTab === 'ai-notebook' && (
          <AiNotebookView onShowToast={showNotification} />
        )}

        {activeTab === 'storage' && (
          <StorageView
            personalQuota={personalQuota}
            onRefresh={fetchPersonalQuota}
            onShowToast={showNotification}
          />
        )}

        {activeTab === 'profile' && (
          <ProfileView
            currentUser={currentUser}
            onUpdateProfile={handleUpdateUserProfile}
            activities={activities}
            onShowToast={showNotification}
            onGoToDrive={() => setActiveTab('documents')}
            initialTab={profileActiveTab}
            onTabChange={setProfileActiveTab}
          />
        )}
      </div>

      </ArchiveExplorerBoundary>

      {/* Modals */}

      <ShareModal
        key={shareItem?.id}
        item={shareItem}
        onClose={() => setShareItem(null)}
        onShareSuccess={(msg) => showNotification(msg, 'success')}
        onChanged={() => { void fetchDriveItems(currentFolderId, searchQuery); }}
      />

      <NewFolderModal
        isOpen={isNewFolderOpen}
        onClose={() => setIsNewFolderOpen(false)}
        onCreateFolder={handleCreateFolder}
        userDepartment={currentUser.department}
        parentFolderId={currentFolderId}
      />

      <MoveFolderModal
        isOpen={movingFolder !== null}
        item={movingFolder ? { id: movingFolder.id, name: movingFolder.name, type: 'folder' } : null}
        driveKind="Personal"
        driveOwnerId={authUser?.id ?? ''}
        onClose={() => setMovingFolder(null)}
        onMove={handleConfirmMove}
      />

      <AdjustQuotaModal
        isOpen={isAdjustQuotaOpen}
        onClose={() => setIsAdjustQuotaOpen(false)}
        quotas={departmentQuotas}
        selectedDeptQuota={selectedDeptForQuota}
        onSaveQuota={handleSaveDepartmentQuota}
      />


      {/* Hộp thoại xử lý trùng tên & xác nhận thời hạn lưu trữ dùng chung */}
      <DriveUploadModals
        conflictModalProps={conflictModalProps}
        retentionModalProps={retentionModalProps}
      />
    </div>
  );
};
